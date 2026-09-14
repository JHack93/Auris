using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Auris.Service.Commands;
using Auris.Service.Hosting;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Windows.Win32;

namespace Auris.Service.Pipe;

/// <summary>Creates server instances of the single command pipe with an explicit DACL (src/Auris.Service/CLAUDE.md §10.1).</summary>
public sealed class PipeServerFactory(IOptions<AurisOptions> options)
{
    private int _instancesCreated;

    public string PipeName => options.Value.Pipe.Name;

    public NamedPipeServerStream Create()
    {
        // The first instance claims the name exclusively: if another process already owns it, fail loudly
        // instead of silently sharing (pipe-squatting defense; also a crude single-instance guard, §14).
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

/// <summary>Runtime per-connection check, applied after the DACL (§10.1).</summary>
public interface IPipeClientAuthorizer
{
    bool IsAllowed(NamedPipeServerStream pipe, out string? reason);
}

public sealed class ActiveConsoleSessionAuthorizer(ISettingsManager settings, ILogger<ActiveConsoleSessionAuthorizer> logger)
    : IPipeClientAuthorizer
{
    public bool IsAllowed(NamedPipeServerStream pipe, out string? reason)
    {
        if (!settings.Current.RequireActiveConsoleSession)
        {
            reason = null;
            return true;
        }

        if (!PInvoke.GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var clientSession))
        {
            reason = "unable to determine the client session";
            return false;
        }

        var activeSession = PInvoke.WTSGetActiveConsoleSessionId();
        if (clientSession != activeSession)
        {
            reason = $"client session {clientSession} is not the active console session {activeSession}";
            logger.LogDebug("Pipe client rejected: {Reason}", reason);
            return false;
        }

        reason = null;
        return true;
    }
}

/// <summary>Per-invocation elevation check through pipe impersonation (§10.2).</summary>
public sealed class PipeCommandCaller(NamedPipeServerStream pipe, string description) : ICommandCaller
{
    public string Description { get; } = description;

    public bool IsElevated()
    {
        var elevated = false;
        pipe.RunAsClient(() =>
        {
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        });
        return elevated;
    }
}
