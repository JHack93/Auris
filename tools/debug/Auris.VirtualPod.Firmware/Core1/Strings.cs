namespace Auris.VirtualPod.Firmware.Core1;

/// <summary>The status strings of src/Auris.Pod/src/ui/i18n.c that the emulated screen shows, by stable language id.</summary>
internal static class Strings
{
    public static string For(ScreenView view, byte languageId)
    {
        var italian = languageId == PodLanguages.Italian;
        return view switch
        {
            ScreenView.NoService => italian ? "Nessun servizio" : "No service",
            ScreenView.BadFirmware => italian ? "Aggiorna\nfirmware" : "Update\nfirmware",
            ScreenView.OutdatedPc => italian ? "Aggiorna\nAuris Nexus" : "Update\nAuris Nexus",
            ScreenView.Unanswered => italian ? "Nessuna risposta" : "Not responding",
            ScreenView.NoPairing => italian ? "Non associato" : "Not paired",
            ScreenView.NoEndpoint => italian ? "Scheda\nnon disponibile" : "Card unavailable",
            ScreenView.Updating => italian ? "Aggiornamento firmware…\nNon scollegare" : "Updating Firmware…\nDon't Unplug",
            ScreenView.Configuring => italian ? "Configurazione…" : "Configuring…",
            ScreenView.Connecting => italian ? "Connessione…" : "Connecting…",
            _ => "",
        };
    }
}
