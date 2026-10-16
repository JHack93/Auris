using System.Diagnostics.CodeAnalysis;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;
using Auris.Service.Hosting;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Windows.Win32;

namespace Auris.Service.Pipe;

/// <summary>Creates server instances of the single command pipe with an explicit DACL (docs/service/10-security.md §10.1).</summary>
public sealed class PipeServerFactory(IOptions<AurisOptions> options)
{
    private int _instancesCreated;

    public string PipeName => options.Value.Pipe.Name;

    public NamedPipeServerStream Create()
    {
        // The first instance claims the name exclusively: if another process already owns it, fail loudly
        // instead of silently sharing (pipe-squatting defense; also a crude single-instance guard, docs/service/07-startup.md §7).
        var first = Interlocked.Increment(ref _instancesCreated) == 1;
        var pipeOptions = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);

        return NamedPipeServerStreamAcl.Create(
            PipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            pipeOptions,
            // Non-zero buffers: a burst of events must not require the client to be mid-read for writes to complete.
            inBufferSize: 64 * 1024,
            outBufferSize: 64 * 1024,
            BuildSecurity());
    }

    private static System.IO.Pipes.PipeSecurity BuildSecurity()
    {
        var security = new System.IO.Pipes.PipeSecurity();

        // Defense in depth: never reachable from the network.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));

        // Interactive users may connect and talk, but may not create server instances of our pipe.
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite & ~PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));

        // The account the service itself runs as (LocalSystem in production, the developer when run from a console).
        using var self = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new PipeAccessRule(self.User!, PipeAccessRights.FullControl, AccessControlType.Allow));

        return security;
    }
}

/// <summary>Runtime per-connection check, applied after the DACL (docs/service/10-security.md §10.1).</summary>
public interface IPipeClientAuthorizer
{
    bool IsAllowed(NamedPipeServerStream pipe, [NotNullWhen(false)] out ConnectionRejectedInfo? rejection);
}

public sealed class ActiveConsoleSessionAuthorizer(ISettingsManager settings, ILogger<ActiveConsoleSessionAuthorizer> logger)
    : IPipeClientAuthorizer
{
    public bool IsAllowed(NamedPipeServerStream pipe, [NotNullWhen(false)] out ConnectionRejectedInfo? rejection)
    {
        if (!settings.Current.RequireActiveConsoleSession)
        {
            rejection = null;
            return true;
        }

        if (!PInvoke.GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var clientSession))
        {
            rejection = new ConnectionRejectedInfo(ConnectionRejectionReason.UnknownSession, "Auris Service could not determine the client session.");
            return false;
        }

        var activeSession = PInvoke.WTSGetActiveConsoleSessionId();
        if (clientSession != activeSession)
        {
            rejection = new ConnectionRejectedInfo(
                ConnectionRejectionReason.NotActiveConsoleSession,
                $"Auris Service only accepts the user signed in at this PC's console: client session {clientSession} is not the active console session {activeSession}.");
            logger.LogDebug("Pipe client rejected: {Reason}", rejection.Message);
            return false;
        }

        rejection = null;
        return true;
    }
}

/// <summary>
/// Identifies the caller of a command for the log, and nothing more (docs/service/10-security.md §10.2, docs/service/18-release-variants.md §18.1). The impersonation this type
/// used to perform is gone with the privilege gate it served: a command's availability is a property of the
/// build, not of the token on the other end of the pipe.
/// </summary>
public sealed class PipeCommandCaller(Guid id, string description) : ICommandCaller
{
    public Guid Id { get; } = id;

    public string Description { get; } = description;
}
