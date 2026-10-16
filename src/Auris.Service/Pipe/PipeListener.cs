using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;
using Auris.Service.Hosting;
using Auris.Service.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Pipe;

/// <summary>
/// Pure accept loop on the single command pipe (docs/service/03-macro-architecture.md §3.9). Accepts immediately at
/// startup — the Command Router answers "initializing" until bootstrap completes (docs/service/07-startup.md §7 step 5). Registered
/// before the Orchestrator so the host stops it after the Orchestrator's final broadcast (docs/service/08-shutdown.md §8 step 5).
/// </summary>
public sealed class PipeListener(
    PipeServerFactory serverFactory,
    IPipeClientAuthorizer authorizer,
    ICommandDispatcher dispatcher,
    UiPipeRegistry registry,
    IHostApplicationLifetime lifetime,
    IShutdownCheckpoint checkpoint,
    ISettingsManager settings,
    ILoggerFactory loggerFactory) : BackgroundService
{
    private readonly ILogger _logger = loggerFactory.CreateLogger<PipeListener>();
    private readonly List<Task> _sessions = [];
    private readonly Lock _sessionsGate = new();

    /// <summary>Bounds the one write to a refused client, which has no session and so no configured close timeout.</summary>
    private static readonly TimeSpan RejectWriteTimeout = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Listening on pipe \\\\.\\pipe\\{PipeName}", serverFactory.PipeName);

        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = serverFactory.Create();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogCritical(ex, "Cannot create pipe '{PipeName}': the name is already owned by another process", serverFactory.PipeName);
                lifetime.StopApplication();
                return;
            }

            try
            {
                await server.WaitForConnectionAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync();
                return;
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Pipe connection attempt failed");
                await server.DisposeAsync();
                continue;
            }

            if (!authorizer.IsAllowed(server, out var rejection))
            {
                _logger.LogWarning("Pipe connection rejected: {Reason}", rejection.Message);
                await RejectAsync(server, rejection);
                continue;
            }

            Accept(server, stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        checkpoint.Report(ShutdownPhaseHints.PipeSessionsClose(settings.Current));
        await base.StopAsync(cancellationToken);
        await registry.CloseAllAsync();

        Task[] sessions;
        lock (_sessionsGate)
        {
            sessions = [.. _sessions];
        }

        await Task.WhenAll(sessions).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>
    /// Tells a refused client why before closing (docs/service/10-security.md §10.1): without it, a user on Remote Desktop
    /// sees only a dropped connection. One line into the pipe's own outbound buffer, so the write completes without the
    /// client reading; closing the handle (not disconnecting) leaves it there for the client to read.
    /// </summary>
    private async Task RejectAsync(NamedPipeServerStream server, ConnectionRejectedInfo rejection)
    {
        try
        {
            using var timeout = new CancellationTokenSource(RejectWriteTimeout);
            var line = JsonSerializer.Serialize(new PipeEvent(PipeEventNames.ConnectionRejected, rejection), PipeProtocol.JsonOptions) + "\n";
            await server.WriteAsync(Encoding.UTF8.GetBytes(line), timeout.Token);
            await server.FlushAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not tell the rejected client why");
        }
        finally
        {
            await server.DisposeAsync();
        }
    }

    private void Accept(NamedPipeServerStream server, CancellationToken stoppingToken)
    {
        // The caller's id is the session's own, not a fresh one: a session-scoped command such as `trace` (docs/service/20-trace-stream.md §20.4) has
        // to subscribe the connection it actually arrived on, and a log line that names a different id is a wrong lead.
        var sessionId = Guid.NewGuid();
        var session = new UiPipeSession(
            server,
            new PipeCommandCaller(sessionId, $"pipe client (session {sessionId:N})"),
            dispatcher,
            loggerFactory.CreateLogger<UiPipeSession>(),
            sessionId,
            new PipeSessionLimits(
                settings.Startup.PipeSessionQueueCapacity,
                settings.Startup.PipeMaxLineBytes,
                () => TimeSpan.FromMilliseconds(settings.Current.PipeSessionCloseTimeoutMs)));

        registry.Register(session);
        _logger.LogDebug("Pipe session {SessionId} connected ({Count} active)", session.Id, registry.Count);

        var run = RunSessionAsync(session, stoppingToken);
        lock (_sessionsGate)
        {
            _sessions.Add(run);
        }
    }

    private async Task RunSessionAsync(UiPipeSession session, CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            // Sessions are not cancelled by stoppingToken: they must outlive it to deliver the final
            // service-stopping event. Registry.CloseAllAsync ends them.
            await session.RunAsync(CancellationToken.None);
        }
        finally
        {
            registry.Unregister(session.Id);
            lock (_sessionsGate)
            {
                _sessions.RemoveAll(t => t.IsCompleted);
            }

            _logger.LogDebug("Pipe session {SessionId} disconnected", session.Id);
        }
    }
}
