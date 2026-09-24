using Auris.Nexus.Client;
using Auris.Nexus.Components.Settings;
using Auris.Nexus.Pages;
using Auris.Nexus.Resources;
using Auris.Nexus.Settings;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Auris.Nexus.Theming;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;

namespace Auris.Nexus.Components;

public partial class Icon
{
    [Parameter, EditorRequired] public string Name { get; set; } = "";

    /// <summary>
    /// The icon's size in CSS pixels at the base root font size (16px). It is rendered in rem (§8.10), so an icon grows
    /// and shrinks with the text beside it when the root size changes; the number only reads as pixels because that
    /// is how every design reference states it.
    /// </summary>
    [Parameter] public int Size { get; set; } = 16;

    private string SizeRem => (Size / 16.0).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "rem";

    private string Stroke => StrokeWidth?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "2";

    [Parameter] public double? StrokeWidth { get; set; }

    [Parameter] public string? Class { get; set; }

    private static RenderFragment Path(string name) => builder =>
    {
        builder.AddMarkupContent(0, Markup(name));
    };

    private static string Markup(string name) => name switch
    {
        // The Auris mark: the same circle-and-arc the titlebar, splash and pod avatars all use.
        "auris" => """<circle cx="12" cy="12" r="9"></circle><path d="M8 12a4 4 0 0 1 8 0"></path><path d="M12 16v3"></path>""",

        // Nav rail (§5's four items, in order).
        "dashboard" => """<rect x="3" y="3" width="7" height="7" rx="1.5"></rect><rect x="14" y="3" width="7" height="7" rx="1.5"></rect><rect x="3" y="14" width="7" height="7" rx="1.5"></rect><rect x="14" y="14" width="7" height="7" rx="1.5"></rect>""",
        "pods" => """<line x1="4" y1="6" x2="20" y2="6"></line><line x1="4" y1="12" x2="20" y2="12"></line><line x1="4" y1="18" x2="20" y2="18"></line>""",
        "cards" => """<line x1="6" y1="10" x2="6" y2="21"></line><line x1="12" y1="4" x2="12" y2="21"></line><line x1="18" y1="14" x2="18" y2="21"></line>""",
        "settings" => """<circle cx="12" cy="12" r="3.2"></circle><path d="M19.4 13.5c.04-.5.04-1 0-1.5l1.9-1.5-2-3.4-2.2.6a7.7 7.7 0 0 0-1.3-.8L15.4 4h-4l-.4 2.9c-.5.2-.9.5-1.3.8l-2.2-.6-2 3.4 1.9 1.5c-.04.5-.04 1 0 1.5l-1.9 1.5 2 3.4 2.2-.6c.4.3.8.6 1.3.8l.4 2.9h4l.4-2.9c.5-.2.9-.5 1.3-.8l2.2.6 2-3.4-1.9-1.5Z"></path>""",

        // Audio entities, split by AudioIdentity.Flow the way §5.5 asks.
        "microphone" => """<path d="M12 1a3 3 0 0 0-3 3v8a3 3 0 0 0 6 0V4a3 3 0 0 0-3-3Z"></path><path d="M19 10v2a7 7 0 0 1-14 0v-2"></path><line x1="12" y1="19" x2="12" y2="23"></line>""",
        "speaker" => """<path d="M11 5 6 9H2v6h4l5 4V5Z"></path><path d="M15.5 8.5a5 5 0 0 1 0 7"></path>""",
        // Muted, one per flow (backlog B2): an input card muted is a microphone struck through, not a speaker.
        "speaker-muted" => """<path d="M11 5 6 9H2v6h4l5 4V5Z"></path><line x1="23" y1="9" x2="17" y2="15"></line><line x1="17" y1="9" x2="23" y2="15"></line>""",
        "microphone-muted" => """<line x1="2" y1="2" x2="22" y2="22"></line><path d="M9 9v3a3 3 0 0 0 5.12 2.12"></path><path d="M15 9.34V4a3 3 0 0 0-5.94-.6"></path><path d="M17 16.95A7 7 0 0 1 5 12v-2"></path><path d="M19 10v2a7 7 0 0 1-.11 1.23"></path><line x1="12" y1="19" x2="12" y2="23"></line>""",

        // Status glyphs. "offline" is the crossed-out wireless mark the mockups use for an absent card.
        "check" => """<polyline points="20 6 9 17 4 12"></polyline>""",
        "offline" => """<path d="M18.36 6.64A9 9 0 0 1 20.77 15"></path><path d="M6.16 6.16a9 9 0 1 0 12.68 12.68"></path><line x1="1" y1="1" x2="23" y2="23"></line>""",
        "dash" => """<line x1="5" y1="12" x2="19" y2="12"></line>""",
        "warning" => """<path d="M12 9v4"></path><path d="M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0Z"></path><path d="M12 17h.01"></path>""",
        "plus" => """<line x1="12" y1="5" x2="12" y2="19"></line><line x1="5" y1="12" x2="19" y2="12"></line>""",
        "handshake" => """<circle cx="12" cy="12" r="9"></circle><polyline points="12 7 12 12 15 14"></polyline>""",

        // Navigation and actions.
        "chevron-right" => """<polyline points="9 18 15 12 9 6"></polyline>""",
        "chevron-left" => """<polyline points="15 18 9 12 15 6"></polyline>""",
        "chevron-down" => """<polyline points="6 9 12 15 18 9"></polyline>""",
        "arrow-right" => """<line x1="5" y1="12" x2="19" y2="12"></line><polyline points="12 5 19 12 12 19"></polyline>""",
        "search" => """<circle cx="11" cy="11" r="7"></circle><line x1="21" y1="21" x2="16.65" y2="16.65"></line>""",
        "refresh" => """<polyline points="23 4 23 10 17 10"></polyline><path d="M20.49 15a9 9 0 1 1-2.12-9.36L23 10"></path>""",
        "trash" => """<polyline points="3 6 5 6 21 6"></polyline><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"></path>""",
        "external" => """<path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"></path><polyline points="15 3 21 3 21 9"></polyline><line x1="10" y1="14" x2="21" y2="3"></line>""",
        "close" => """<line x1="5" y1="5" x2="19" y2="19"></line><line x1="19" y1="5" x2="5" y2="19"></line>""",
        "terminal" => """<rect x="3" y="4" width="18" height="16" rx="2"></rect><polyline points="8 9 11 12 8 15"></polyline><line x1="13" y1="15" x2="16" y2="15"></line>""",
        "chip" => """<rect x="6" y="6" width="12" height="12" rx="2"></rect><path d="M9 2v3M15 2v3M9 19v3M15 19v3M2 9h3M2 15h3M19 9h3M19 15h3"></path>""",

        // Window controls. Drawn on the same 24-unit grid as everything else so one Size parameter governs.
        "win-minimize" => """<line x1="4" y1="12" x2="20" y2="12"></line>""",
        "win-maximize" => """<rect x="4.5" y="4.5" width="15" height="15" rx="2.5"></rect>""",
        "win-restore" => """<rect x="4.5" y="8" width="11.5" height="11.5" rx="2.5"></rect><path d="M8 8V6.5A2.5 2.5 0 0 1 10.5 4h7A2.5 2.5 0 0 1 20 6.5v7A2.5 2.5 0 0 1 17.5 16H16"></path>""",

        // Dock positions (§7.3). Filled bars rather than strokes, so the two read as different at 13px.
        "dock-bottom" => """<rect x="3" y="3" width="18" height="18" rx="2"></rect><rect x="3" y="15" width="18" height="6" fill="currentColor" stroke="none"></rect>""",
        "dock-right" => """<rect x="3" y="3" width="18" height="18" rx="2"></rect><rect x="15" y="3" width="6" height="18" fill="currentColor" stroke="none"></rect>""",

        _ => """<circle cx="12" cy="12" r="9"></circle>""",
    };
}
