namespace Auris.Nexus.Components.Icons;

/// <summary>
/// Nexus's icon set (docs/nexus/08-theming.md §8.8): Fluent UI System Icons, Regular style, paths copied from the <c>@fluentui/svg-icons</c>
/// package (MIT, <c>FLUENT-ICONS-LICENSE.txt</c> beside this file) — embedded, so nothing is fetched at runtime.
/// Where Fluent has nothing that fits, the glyph is our own, drawn to Fluent's 1.5 line on the 24 grid.
/// </summary>
public sealed class FluentIconSet : IIconSet
{
    // Fluent, Regular. Most are published on the 24 grid; the few only published on the 20 grid keep it.
    private static readonly IconGlyph Grid = Fill(24, """<path d="M8.75 13C9.99 13 11 14 11 15.25v3.5C11 19.99 10 21 8.75 21h-3.5C4.01 21 3 20 3 18.75v-3.5C3 14.01 4 13 5.25 13zm10 0c1.24 0 2.25 1 2.25 2.25v3.5c0 1.24-1 2.25-2.25 2.25h-3.5C14.01 21 13 20 13 18.75v-3.5c0-1.24 1-2.25 2.25-2.25zm-10 1.5h-3.5a.75.75 0 0 0-.75.75v3.5c0 .41.34.75.75.75h3.5c.41 0 .75-.34.75-.75v-3.5a.75.75 0 0 0-.75-.75m10 0h-3.5a.75.75 0 0 0-.75.75v3.5c0 .41.34.75.75.75h3.5c.41 0 .75-.34.75-.75v-3.5a.75.75 0 0 0-.75-.75M8.75 3C9.99 3 11 4 11 5.25v3.5C11 9.99 10 11 8.75 11h-3.5C4.01 11 3 10 3 8.75v-3.5C3 4.01 4 3 5.25 3zm10 0C19.99 3 21 4 21 5.25v3.5C21 9.99 20 11 18.75 11h-3.5C14.01 11 13 10 13 8.75v-3.5C13 4.01 14 3 15.25 3zm-10 1.5h-3.5a.75.75 0 0 0-.75.75v3.5c0 .41.34.75.75.75h3.5c.41 0 .75-.34.75-.75v-3.5a.75.75 0 0 0-.75-.75m10 0h-3.5a.75.75 0 0 0-.75.75v3.5c0 .41.34.75.75.75h3.5c.41 0 .75-.34.75-.75v-3.5a.75.75 0 0 0-.75-.75"/>""");
    private static readonly IconGlyph DeviceEq = Fill(24, """<path d="M12 3c.38 0 .7.28.74.65l.01.1v16.5a.75.75 0 0 1-1.5.1V3.75c0-.41.34-.75.75-.75M8.25 6c.38 0 .7.28.75.65v10.6a.75.75 0 0 1-1.49.1V6.75c0-.41.33-.75.74-.75m7.5 0c.37 0 .69.28.74.65v10.6a.75.75 0 0 1-1.49.1V6.75c0-.41.33-.75.74-.75m-11 3c.38 0 .7.28.74.65l.01.1v4.5a.75.75 0 0 1-1.5.1v-4.6c0-.41.34-.75.75-.75m14.5 0c.38 0 .7.28.75.65v4.6a.75.75 0 0 1-1.5.1v-4.6c0-.41.34-.75.75-.75"/>""");
    private static readonly IconGlyph Settings = Fill(24, """<path d="M12.01 2.25q1.11.01 2.18.25c.32.07.55.33.59.65l.17 1.53a1.38 1.38 0 0 0 1.92 1.11l1.4-.61c.3-.13.64-.06.85.17a10 10 0 0 1 2.2 3.8c.1.3 0 .63-.26.82l-1.25.92a1.38 1.38 0 0 0 0 2.22l1.25.92c.26.19.36.52.27.82a10 10 0 0 1-2.2 3.8.75.75 0 0 1-.85.17l-1.4-.62a1.38 1.38 0 0 0-1.93 1.12l-.17 1.52a.75.75 0 0 1-.58.65 9.5 9.5 0 0 1-4.4 0 .75.75 0 0 1-.57-.65l-.17-1.52a1.38 1.38 0 0 0-1.93-1.11l-1.4.62a.75.75 0 0 1-.85-.18 10 10 0 0 1-2.2-3.8c-.1-.3 0-.63.26-.82l1.25-.92a1.38 1.38 0 0 0 0-2.22l-1.24-.92a.75.75 0 0 1-.28-.82 10 10 0 0 1 2.2-3.8c.23-.23.57-.3.86-.17l1.4.62c.4.17.86.15 1.25-.08.38-.22.63-.6.68-1.04l.17-1.53a.75.75 0 0 1 .58-.65q1.08-.24 2.2-.25m0 1.5q-.67 0-1.35.12l-.11.97a2.9 2.9 0 0 1-4.03 2.33l-.9-.4A8 8 0 0 0 4.29 9.1l.8.59a2.88 2.88 0 0 1 0 4.64l-.8.59a8 8 0 0 0 1.35 2.32l.9-.4a2.88 2.88 0 0 1 4.02 2.32l.1.99q1.35.22 2.7 0l.1-.99a2.88 2.88 0 0 1 4.02-2.32l.9.4a8 8 0 0 0 1.35-2.32l-.8-.59a2.88 2.88 0 0 1 0-4.64l.8-.59a8 8 0 0 0-1.35-2.32l-.9.4q-.55.24-1.15.24c-1.47 0-2.7-1.1-2.86-2.57l-.11-.97q-.68-.11-1.34-.12M12 8.25a3.75 3.75 0 1 1 0 7.5 3.75 3.75 0 0 1 0-7.5m0 1.5a2.25 2.25 0 1 0 0 4.5 2.25 2.25 0 0 0 0-4.5"/>""");
    private static readonly IconGlyph Mic = Fill(24, """<path d="M18.25 11c.38 0 .7.28.74.65l.01.1v.5a6.75 6.75 0 0 1-6.25 6.73v2.27a.75.75 0 0 1-1.5.1v-2.37A6.75 6.75 0 0 1 5 12.48v-.73a.75.75 0 0 1 1.5-.1v.6a5.25 5.25 0 0 0 5.03 5.25h.72a5.25 5.25 0 0 0 5.25-5.03v-.72c0-.41.34-.75.75-.75M12 2a4 4 0 0 1 4 4v6a4 4 0 0 1-8 0V6a4 4 0 0 1 4-4m0 1.5A2.5 2.5 0 0 0 9.5 6v6a2.5 2.5 0 0 0 5 0V6A2.5 2.5 0 0 0 12 3.5"/>""");
    private static readonly IconGlyph MicOff = Fill(24, """<path d="M3.28 2.22a.75.75 0 1 0-1.06 1.06L8 9.06V12a4 4 0 0 0 6.25 3.3l1.14 1.15a5.2 5.2 0 0 1-3.14 1.05h-.72a5.25 5.25 0 0 1-5.03-5.25v-.6a.75.75 0 0 0-1.5.1v.74a6.75 6.75 0 0 0 6.25 6.5v2.36a.75.75 0 0 0 1.5-.1v-2.27c1.4-.1 2.68-.63 3.71-1.46l4.26 4.26a.75.75 0 0 0 1.06-1.06zm9.88 12q-.53.27-1.16.28A2.5 2.5 0 0 1 9.5 12v-1.44zM14.5 6v5.32l1.43 1.43q.07-.37.07-.75V6a4 4 0 0 0-7.86-1.04L9.5 6.32V6a2.5 2.5 0 0 1 5 0m2.7 8.01 1.14 1.15q.64-1.34.66-2.91v-.6a.75.75 0 0 0-1.5.1v.72a5 5 0 0 1-.3 1.54"/>""");
    private static readonly IconGlyph Speaker2 = Fill(24, """<path d="M15 4.25a1.25 1.25 0 0 0-2.08-.93L8.42 7.3a.8.8 0 0 1-.49.19H4.25C3.01 7.5 2 8.5 2 9.75v4.5c0 1.24 1 2.25 2.25 2.25h3.68q.28 0 .5.19l4.49 3.99c.8.72 2.08.14 2.08-.93zM9.42 8.43l4.08-3.62v14.38l-4.08-3.63A2.3 2.3 0 0 0 7.93 15H4.25a.75.75 0 0 1-.75-.75v-4.5c0-.42.34-.75.75-.75h3.68c.55 0 1.08-.2 1.5-.57M19 5.9a.75.75 0 0 1 1.05.15 10 10 0 0 1 0 11.9.75.75 0 1 1-1.2-.9 8.5 8.5 0 0 0 0-10.1.75.75 0 0 1 .15-1.05m-1.85 2.47a.75.75 0 0 1 1.02.3 7 7 0 0 1 0 6.66.75.75 0 0 1-1.32-.72 5.5 5.5 0 0 0 0-5.22.75.75 0 0 1 .3-1.02"/>""");
    private static readonly IconGlyph SpeakerMute = Fill(24, """<path d="M12.92 3.32c.8-.72 2.08-.15 2.08.93v15.5a1.25 1.25 0 0 1-2.08.93l-4.5-4a.8.8 0 0 0-.49-.18H4.25C3.01 16.5 2 15.49 2 14.25v-4.5C2 8.5 3 7.5 4.25 7.5h3.68q.28 0 .5-.2zm.58 1.49L9.42 8.43c-.4.37-.94.57-1.49.57H4.25a.75.75 0 0 0-.75.75v4.5c0 .41.34.75.75.75h3.68c.55 0 1.08.2 1.5.56l4.07 3.63zm2.72 4.4c.3-.28.77-.28 1.06 0L19 10.95l1.72-1.72a.75.75 0 1 1 1.06 1.06L20.06 12l1.72 1.72a.75.75 0 0 1-1.06 1.06L19 13.06l-1.72 1.72a.75.75 0 1 1-1.06-1.06L17.94 12l-1.72-1.72a.75.75 0 0 1 0-1.06"/>""");
    private static readonly IconGlyph Checkmark = Fill(24, """<path d="M4.53 12.97a.75.75 0 0 0-1.06 1.06l4.5 4.5c.3.3.77.3 1.06 0l11-11a.75.75 0 0 0-1.06-1.06L8.5 16.94z"/>""");
    private static readonly IconGlyph Subtract = Fill(24, """<path d="M3.75 12.5h16.5a.75.75 0 0 0 0-1.5H3.75a.75.75 0 0 0 0 1.5"/>""");
    private static readonly IconGlyph Warning = Fill(24, """<path d="M9.14 3.7a3.25 3.25 0 0 1 5.72 0l6.74 12.5a3.25 3.25 0 0 1-2.86 4.8H5.25a3.25 3.25 0 0 1-2.86-4.8zm4.4.72a1.75 1.75 0 0 0-3.08 0L3.7 16.92a1.75 1.75 0 0 0 1.54 2.58h13.5a1.75 1.75 0 0 0 1.53-2.58zM12 15a1 1 0 1 1 0 2 1 1 0 0 1 0-2m0-7.5c.41 0 .75.34.75.75v4.5a.75.75 0 0 1-1.5 0v-4.5c0-.41.34-.75.75-.75"/>""");
    private static readonly IconGlyph ErrorCircle = Fill(24, """<path d="M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20m0 1.5a8.5 8.5 0 1 0 0 17 8.5 8.5 0 0 0 0-17m0 11a1 1 0 1 1 0 2 1 1 0 0 1 0-2M12 7c.37 0 .69.28.74.65v4.6a.75.75 0 0 1-1.48.1l-.01-.1v-4.5c0-.41.33-.75.74-.75"/>""");
    private static readonly IconGlyph QuestionCircle = Fill(24, """<path d="M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20m0 1.67a8.34 8.34 0 0 0 0 16.66 8.34 8.34 0 0 0 0-16.66m0 11.83a1 1 0 1 1 0 2 1 1 0 0 1 0-2m0-8.75a2.75 2.75 0 0 1 2.75 2.75c0 1.01-.3 1.57-1.05 2.36l-.17.17c-.62.62-.78.89-.78 1.47a.75.75 0 0 1-1.5 0c0-1.01.3-1.57 1.05-2.36l.17-.17c.62-.62.78-.89.78-1.47a1.25 1.25 0 0 0-2.5-.13v.13a.75.75 0 0 1-1.5 0A2.75 2.75 0 0 1 12 6.75"/>""");
    private static readonly IconGlyph PlugDisconnected = Fill(24, """<path d="M21.78 3.28a.75.75 0 0 0-1.06-1.06l-2.01 2.01a4.25 4.25 0 0 0-5.47.46l-1.06 1.07c-.69.69-.69 1.8 0 2.48l3.58 3.58c.69.69 1.8.69 2.48 0l1.07-1.06a4.25 4.25 0 0 0 .46-5.47zm-3.59 2.48.03.02.02.03a2.75 2.75 0 0 1 0 3.88l-1.06 1.07c-.1.1-.26.1-.36 0l-3.58-3.58a.25.25 0 0 1 0-.36l1.07-1.06a2.75 2.75 0 0 1 3.88 0m-7.41 5.52a.75.75 0 1 0-1.06-1.06L8 11.94l-.47-.47a.75.75 0 0 0-1.06 0l-1.78 1.77a4.25 4.25 0 0 0-.46 5.47l-2.01 2.01a.75.75 0 1 0 1.06 1.06l2.01-2.01a4.25 4.25 0 0 0 5.47-.46l1.77-1.78c.3-.3.3-.77 0-1.06l-.47-.47 1.72-1.72a.75.75 0 1 0-1.06-1.06L11 14.94 9.06 13zm-3.31 2.25 3 3 .47.47-1.25 1.24a2.75 2.75 0 0 1-3.88 0l-.05-.05a2.75 2.75 0 0 1 0-3.88L7 13.06z"/>""");
    private static readonly IconGlyph LinkOff = Fill(24, """<path d="M2.22 2.22c.3-.3.77-.3 1.06 0l18.5 18.5a.75.75 0 0 1-1.06 1.06L15.94 17h-1.19a.75.75 0 0 1-.26-1.45l-2.8-2.8H7a.75.75 0 0 1-.1-1.5h3.29L7.44 8.5H7a3.5 3.5 0 0 0-.2 7h2.45a.75.75 0 0 1 .11 1.5H7a5 5 0 0 1-.97-9.9L2.22 3.27a.75.75 0 0 1 0-1.06M17 7a5 5 0 0 1 2.5 9.33l-1.1-1.12a3.5 3.5 0 0 0-1.2-6.7L17 8.5h-2.25a.75.75 0 0 1-.11-1.5H17m0 4.25a.75.75 0 0 1 .1 1.5h-1.17l-1.5-1.5z"/>""");
    private static readonly IconGlyph Add =Fill(24, """<path d="M12 3.25c.41 0 .75.34.75.75v7.25H20a.75.75 0 0 1 0 1.5h-7.25V20a.75.75 0 0 1-1.5 0v-7.25H4a.75.75 0 0 1 0-1.5h7.25V4c0-.41.34-.75.75-.75"/>""");
    private static readonly IconGlyph ArrowClockwise = Fill(24, """<path d="M12 4.5a7.5 7.5 0 1 0 7.42 6.4c-.07-.46.26-.9.72-.9.37 0 .7.26.76.62q.1.67.1 1.38a9 9 0 1 1-3-6.7V4.24a.75.75 0 0 1 1.5 0v3c0 .41-.34.75-.75.75h-3a.75.75 0 0 1 0-1.5h1.35a7.5 7.5 0 0 0-5.1-2"/>""");
    private static readonly IconGlyph ArrowSync = Fill(24, """<path d="M16.25 5.18c-.25.33-.19.8.14 1.05a7.24 7.24 0 0 1-3.6 12.98l.68-.68a.75.75 0 0 0-.98-1.13l-.08.07-2 2a.75.75 0 0 0-.07.98l.07.08 2 2a.75.75 0 0 0 1.13-.98l-.07-.08-.75-.75A8.75 8.75 0 0 0 17.3 5.04a.75.75 0 0 0-1.05.14m-5.72-3.71c-.3.3-.3.77 0 1.06l.75.75a8.75 8.75 0 0 0-4.85 15.47.75.75 0 1 0 .96-1.16A7.23 7.23 0 0 1 11.2 4.8l-.68.68a.75.75 0 1 0 1.06 1.06l2-2c.3-.3.3-.77 0-1.06l-2-2a.75.75 0 0 0-1.06 0"/>""");
    private static readonly IconGlyph ArrowReset = Fill(24, """<path d="M6.78 2.72c.3.3.3.77 0 1.06L4.56 6h8.69a7.75 7.75 0 1 1-7.75 7.75.75.75 0 0 1 1.5 0 6.25 6.25 0 1 0 6.25-6.25H4.56l2.22 2.22a.75.75 0 1 1-1.06 1.06l-3.5-3.5a.75.75 0 0 1 0-1.06l3.5-3.5c.3-.3.77-.3 1.06 0"/>""");
    private static readonly IconGlyph DeveloperBoard = Fill(24, """<path d="M15.25 2c.38 0 .7.28.74.65l.01.1v2.33A3.8 3.8 0 0 1 18.93 8h2.32a.75.75 0 0 1 .1 1.5H19v1.75h2.25c.38 0 .7.28.74.65l.01.1c0 .38-.28.7-.65.74l-.1.01H19v1.75h2.25c.38 0 .7.28.74.65l.01.1c0 .38-.28.7-.65.74l-.1.01h-2.33A3.8 3.8 0 0 1 16 18.92v2.33a.75.75 0 0 1-1.5.1V19h-1.75v2.25c0 .38-.28.7-.65.74L12 22a.75.75 0 0 1-.74-.65l-.01-.1V19H9.5v2.25c0 .38-.28.7-.65.74l-.1.01a.75.75 0 0 1-.74-.65l-.01-.1v-2.32A3.8 3.8 0 0 1 5.08 16H2.75a.75.75 0 0 1-.1-1.5H5v-1.75H2.75a.75.75 0 0 1-.74-.65L2 12c0-.38.28-.7.65-.74l.1-.01H5V9.5H2.75a.75.75 0 0 1-.74-.65L2 8.75c0-.38.28-.7.65-.74l.1-.01h2.33A3.8 3.8 0 0 1 8 5.07V2.75a.75.75 0 0 1 1.5-.1V5h1.75V2.75c0-.38.28-.7.65-.74L12 2c.38 0 .7.28.74.65l.01.1V5h1.75V2.75c0-.35.23-.64.55-.72l.1-.02zm0 4.5h-6.5c-1.24 0-2.25 1-2.25 2.25v6.5c0 1.24 1 2.25 2.25 2.25h6.5c1.24 0 2.25-1 2.25-2.25v-6.5c0-1.24-1-2.25-2.25-2.25M12 9a3 3 0 1 1 0 6 3 3 0 0 1 0-6m0 1.5a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3"/>""");
    private static readonly IconGlyph Code = Fill(24, """<path d="m8.07 18.94 6.5-14.5a.75.75 0 0 1 1.4.52l-.04.1-6.5 14.5a.75.75 0 0 1-1.4-.52zl6.5-14.5zm-5.85-7.47 4.25-4.25a.75.75 0 0 1 1.13.98l-.07.08L3.81 12l3.72 3.72a.75.75 0 0 1-.98 1.13l-.08-.07-4.25-4.25a.75.75 0 0 1-.07-.98zl4.25-4.25zm14.25-4.25a.75.75 0 0 1 .98-.07l.08.07 4.25 4.25c.27.27.3.68.07.98l-.07.08-4.25 4.25a.75.75 0 0 1-1.13-.98l.07-.08L20.19 12l-3.72-3.72a.75.75 0 0 1 0-1.06"/>""");
    private static readonly IconGlyph InfoCircle = Fill(24, """<path d="M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20m0 1.5a8.5 8.5 0 1 0 0 17 8.5 8.5 0 0 0 0-17m0 7c.41 0 .75.34.75.75v5a.75.75 0 0 1-1.5 0v-5c0-.41.34-.75.75-.75M12 9a1 1 0 1 0 0-2 1 1 0 0 0 0 2"/>""");
    private static readonly IconGlyph CopyGlyph = Fill(24, """<path d="M8.5 8.5H6.25c-.97 0-1.75.78-1.75 1.75v7.5c0 .97.78 1.75 1.75 1.75h5c.88 0 1.6-.65 1.73-1.5h1.5a3.25 3.25 0 0 1-3.23 3h-5A3.25 3.25 0 0 1 3 17.75v-7.5C3 8.45 4.46 7 6.25 7H8.5zM17.75 3C19.55 3 21 4.46 21 6.25v7.5c0 1.8-1.46 3.25-3.25 3.25h-5a3.25 3.25 0 0 1-3.25-3.25v-7.5C9.5 4.45 10.96 3 12.75 3zm-5 1.5c-.97 0-1.75.78-1.75 1.75v7.5c0 .97.78 1.75 1.75 1.75h5c.97 0 1.75-.78 1.75-1.75v-7.5c0-.97-.78-1.75-1.75-1.75z"/>""");
    private static readonly IconGlyph FolderOpen = Fill(24, """<path d="M3.5 6.25c0-.97.78-1.75 1.75-1.75h2.88q.31 0 .53.22l2.06 2.06q.22.22.53.22h5.5c.97 0 1.75.78 1.75 1.75q0 .13.04.25H8.72c-1.34 0-2.58.71-3.25 1.87L3.5 14.28zM2 17.79A3.25 3.25 0 0 0 5.25 21h11.04c1.33 0 2.57-.72 3.24-1.88l3.03-5.25A3.25 3.25 0 0 0 19.96 9a1 1 0 0 0 .04-.25c0-1.8-1.45-3.25-3.25-3.25h-5.19L9.72 3.66c-.42-.42-1-.66-1.6-.66H5.26A3.25 3.25 0 0 0 2 6.25v11.54m6.72-7.3h11.03a1.75 1.75 0 0 1 1.51 2.63l-3.03 5.25c-.4.7-1.14 1.13-1.95 1.13H5.25a1.75 1.75 0 0 1-1.51-2.63l3.03-5.25c.4-.7 1.14-1.12 1.95-1.12"/>""");
    private static readonly IconGlyph Open = Fill(24, """<path d="M6.25 4.5c-.97 0-1.75.78-1.75 1.75v11.5c0 .97.78 1.75 1.75 1.75h11.5c.97 0 1.75-.78 1.75-1.75v-4a.75.75 0 0 1 1.5 0v4c0 1.8-1.46 3.25-3.25 3.25H6.25A3.25 3.25 0 0 1 3 17.75V6.25C3 4.45 4.46 3 6.25 3h4a.75.75 0 0 1 0 1.5zM13 3.75c0-.41.34-.75.75-.75h6.5c.41 0 .75.34.75.75v6.5a.75.75 0 0 1-1.5 0V5.56l-5.22 5.22a.75.75 0 0 1-1.06-1.06l5.22-5.22h-4.69a.75.75 0 0 1-.75-.75"/>""");
    private static readonly IconGlyph ChevronLeft = Fill(24, """<path d="M15.53 4.22c.3.3.3.77 0 1.06L8.81 12l6.72 6.72a.75.75 0 1 1-1.06 1.06l-7.25-7.25a.75.75 0 0 1 0-1.06l7.25-7.25c.3-.3.77-.3 1.06 0"/>""");
    private static readonly IconGlyph ChevronRight = Fill(24, """<path d="M8.47 4.22c-.3.3-.3.77 0 1.06L15.19 12l-6.72 6.72a.75.75 0 1 0 1.06 1.06l7.25-7.25c.3-.3.3-.77 0-1.06L9.53 4.22a.75.75 0 0 0-1.06 0"/>""");
    private static readonly IconGlyph ChevronUp = Fill(24, """<path d="M4.22 15.53c.3.3.77.3 1.06 0L12 8.81l6.72 6.72a.75.75 0 1 0 1.06-1.06l-7.25-7.25a.75.75 0 0 0-1.06 0l-7.25 7.25c-.3.3-.3.77 0 1.06"/>""");
    private static readonly IconGlyph ChevronDown = Fill(24, """<path d="M4.22 8.47c.3-.3.77-.3 1.06 0L12 15.19l6.72-6.72a.75.75 0 1 1 1.06 1.06l-7.25 7.25c-.3.3-.77.3-1.06 0L4.22 9.53a.75.75 0 0 1 0-1.06"/>""");
    private static readonly IconGlyph ChevronCircleRight = Fill(24, """<path d="M2 12a10 10 0 1 1 20 0 10 10 0 0 1-20 0m1.5 0a8.5 8.5 0 1 0 17 0 8.5 8.5 0 0 0-17 0m6.47 4.53a.75.75 0 0 1 0-1.06L13.44 12 9.97 8.53a.75.75 0 0 1 1.06-1.06l4 4c.3.3.3.77 0 1.06l-4 4c-.3.3-.77.3-1.06 0"/>""");
    private static readonly IconGlyph Search = Fill(24, """<path d="M16.1 17.16a8 8 0 1 1 1.06-1.06l4.62 4.62a.75.75 0 1 1-1.06 1.06zM17.5 11a6.5 6.5 0 1 0-13 0 6.5 6.5 0 0 0 13 0"/>""");
    // Fluent "alert", Regular and Filled: the bell, and the bell while a problem is still active (docs/nexus/05-screens.md §5.9).
    private static readonly IconGlyph Alert = Fill(24, """<path d="M12 2a7.5 7.5 0 0 1 7.5 7.25v4.35l1.38 3.15a1.25 1.25 0 0 1-1.15 1.75H15a3 3 0 0 1-6 .18v-.18H4.28a1.25 1.25 0 0 1-1.15-1.75L4.5 13.6V9.5C4.5 5.35 7.85 2 12 2m1.5 16.5h-3a1.5 1.5 0 0 0 3 .15zM12 3.5c-3.32 0-6 2.67-6 6v4.41L4.66 17h14.7L18 13.91V9.51l-.01-.23A6 6 0 0 0 12 3.5"/>""");
    private static readonly IconGlyph AlertFilled = Fill(24, """<path d="M9.04 19h5.92a3 3 0 0 1-5.92 0M12 2a7.5 7.5 0 0 1 7.5 7.5v4l1.42 3.16a.95.95 0 0 1-.87 1.34H3.95a.95.95 0 0 1-.87-1.34L4.5 13.5V9.49l.01-.25A7.5 7.5 0 0 1 12 2"/>""");
    private static readonly IconGlyph Dismiss = Fill(24, """<path d="m4.4 4.55.07-.08a.75.75 0 0 1 .98-.07l.08.07L12 10.94l6.47-6.47a.75.75 0 1 1 1.06 1.06L13.06 12l6.47 6.47c.27.27.3.68.07.98l-.07.08a.75.75 0 0 1-.98.07l-.08-.07L12 13.06l-6.47 6.47a.75.75 0 0 1-1.06-1.06L10.94 12 4.47 5.53a.75.75 0 0 1-.07-.98l.07-.08z"/>""");
    private static readonly IconGlyph Square = Fill(24, """<path d="M3 6.25C3 4.45 4.46 3 6.25 3h11.5C19.55 3 21 4.46 21 6.25v11.5c0 1.8-1.46 3.25-3.25 3.25H6.25A3.25 3.25 0 0 1 3 17.75zM6.25 4.5c-.97 0-1.75.78-1.75 1.75v11.5c0 .97.78 1.75 1.75 1.75h11.5c.97 0 1.75-.78 1.75-1.75V6.25c0-.97-.78-1.75-1.75-1.75z"/>""");
    private static readonly IconGlyph SquareMultiple = Fill(24, """<path d="M7.52 5H6c.13-1.68 1.53-3 3.24-3h8A4.75 4.75 0 0 1 22 6.75v8a3.25 3.25 0 0 1-3 3.24v-1.5c.85-.13 1.5-.86 1.5-1.74v-8c0-1.8-1.46-3.25-3.25-3.25h-8c-.88 0-1.61.65-1.73 1.5M5.25 6A3.25 3.25 0 0 0 2 9.25v9.5C2 20.55 3.46 22 5.25 22h9.5c1.8 0 3.25-1.46 3.25-3.25v-9.5C18 7.45 16.55 6 14.75 6zM3.5 9.25c0-.97.78-1.75 1.75-1.75h9.5c.97 0 1.75.78 1.75 1.75v9.5c0 .97-.78 1.75-1.75 1.75h-9.5c-.97 0-1.75-.78-1.75-1.75z"/>""");
    private static readonly IconGlyph WindowConsole = Fill(20, """<path d="M5.65 9.15c.2-.2.5-.2.7 0l2 2a.5.5 0 0 1 0 .7l-2 2a.5.5 0 0 1-.7-.7l1.64-1.65-1.64-1.65a.5.5 0 0 1 0-.7M14.5 13h-5a.5.5 0 0 0 0 1h5a.5.5 0 0 0 0-1M3 5.5A2.5 2.5 0 0 1 5.5 3h9A2.5 2.5 0 0 1 17 5.5v9a2.5 2.5 0 0 1-2.5 2.5h-9A2.5 2.5 0 0 1 3 14.5zM16 6v-.5c0-.83-.68-1.5-1.5-1.5h-9C4.67 4 4 4.67 4 5.5V6zM4 7v7.5c0 .83.67 1.5 1.5 1.5h9c.82 0 1.5-.67 1.5-1.5V7z"/>""");
    private static readonly IconGlyph Delete = Fill(24, """<path d="M10 5h4a2 2 0 1 0-4 0M8.5 5a3.5 3.5 0 1 1 7 0h5.75a.75.75 0 0 1 0 1.5h-1.32l-1.17 12.11A3.75 3.75 0 0 1 15.03 22H8.97a3.75 3.75 0 0 1-3.73-3.39L4.07 6.5H2.75a.75.75 0 0 1 0-1.5zm2 4.75a.75.75 0 0 0-1.5 0v7.5a.75.75 0 0 0 1.5 0zM14.25 9c.41 0 .75.34.75.75v7.5a.75.75 0 0 1-1.5 0v-7.5c0-.41.34-.75.75-.75m-7.52 9.47a2.25 2.25 0 0 0 2.24 2.03h6.06c1.15 0 2.12-.88 2.24-2.03L18.42 6.5H5.58z"/>""");
    private static readonly IconGlyph PanelBottom = Fill(20, """<path d="M5 3a3 3 0 0 0-3 3v7a3 3 0 0 0 3 3h10a3 3 0 0 0 3-3V6a3 3 0 0 0-3-3zM3 6c0-1.1.9-2 2-2h10a2 2 0 0 1 2 2v5H3zm0 6h14v1a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>""");
    private static readonly IconGlyph PanelRight = Fill(24, """<path d="M22 7.25C22 5.45 20.54 4 18.75 4H5.25A3.25 3.25 0 0 0 2 7.25v9.5C2 18.55 3.46 20 5.25 20h13.5c1.8 0 3.25-1.46 3.25-3.25zM14.5 5.5v13H5.25c-.97 0-1.75-.78-1.75-1.75v-9.5c0-.97.78-1.75 1.75-1.75zm1.5 0h2.75c.97 0 1.75.78 1.75 1.75v9.5c0 .97-.78 1.75-1.75 1.75H16z"/>""");
    private static readonly IconGlyph WindowNew = Fill(24, """<path d="M17.75 3C19.55 3 21 4.46 21 6.25v8.5a3.25 3.25 0 0 1-3.01 3.24A3.25 3.25 0 0 1 14.75 21h-6A5.75 5.75 0 0 1 3 15.25v-6a3.25 3.25 0 0 1 3-3.24C6.14 4.33 7.55 3 9.26 3zM6 7.52c-.85.12-1.5.85-1.5 1.73v6c0 2.35 1.9 4.25 4.25 4.25h6c.88 0 1.6-.65 1.73-1.5H9.25A3.25 3.25 0 0 1 6 14.75zM9.25 4.5c-.97 0-1.75.78-1.75 1.75v8.5c0 .97.78 1.75 1.75 1.75h8.5c.97 0 1.75-.78 1.75-1.75v-8.5c0-.97-.78-1.75-1.75-1.75zm7 2.5c.41 0 .75.34.75.75v4.5a.75.75 0 0 1-1.5 0V9.56l-4.22 4.22a.75.75 0 1 1-1.06-1.06l4.22-4.22h-2.69a.75.75 0 0 1 0-1.5z"/>""");

    // Our own drawings. The app logo is not one: it has colours of its own, so it is Components/AppLogo.razor.
    // A Pod: its round screen and the volume arc, open at the bottom like the Pod's own slider.
    private static readonly IconGlyph OnePod = Stroke(1.5, """<circle cx="12" cy="12" r="8.75"/><path d="M8.46 15.54A5 5 0 1 1 15.54 15.54"/>""");

    // Creating a Pod: OnePod unchanged and centred, two filled sparkles over its top right, the ring carved away around
    // them as Fluent's sparkle variants do. The sparkles' midpoint sits on the 45° radius at 8.6 from the centre, each
    // 3.9 off it on the perpendicular: the big one (r 4.5) upper left, the small one (r 2.3) lower right. Each is four
    // quadratic curves through its tips, control points 0.16 r from the centre. The viewBox grows evenly around (12, 12)
    // until the big sparkle's top tip fits, so the Pod stays centred (docs/nexus/08-theming.md §8.8).
    private const string Sparkles = "M15.32 -1.34Q16.04 2.44 19.82 3.16Q16.04 3.88 15.32 7.66Q14.6 3.88 10.82 3.16Q14.6 2.44 15.32 -1.34ZM20.84 6.38Q21.21 8.31 23.14 8.68Q21.21 9.04 20.84 10.98Q20.47 9.04 18.54 8.68Q20.47 8.31 20.84 6.38Z";

    private static readonly IconGlyph CreatePodGlyph = new("-1.75 -1.75 27.5 27.5", IconPaint.Stroke,
        $"""<defs><mask id="{IconGlyph.IdToken}" maskUnits="userSpaceOnUse" x="-6" y="-6" width="36" height="36"><rect x="-6" y="-6" width="36" height="36" fill="#fff" stroke="none"/><path d="{Sparkles}" fill="#000" stroke="#000" stroke-width="3.4"/></mask></defs><g mask="url(#{IconGlyph.IdToken})"><circle cx="12" cy="12" r="8.75"/><path d="M8.46 15.54A5 5 0 1 1 15.54 15.54"/></g><path d="{Sparkles}" fill="currentColor" stroke-width="0.6"/>""",
        1.5);

    // Two Pods: the detailed one top-left, a second one behind it at 45°, 88% the size and only its outline, cut back
    // where it passes behind with a gap (the arc stops on the circle of radius 8.56 around the front one).
    private static readonly IconGlyph TwoPods = Stroke(1.5, """<circle cx="9.31" cy="9.31" r="7.31"/><path d="M6.21 12.41A4.39 4.39 0 1 1 12.41 12.41"/><path d="M17.87 9.5A6.47 6.47 0 1 1 9.5 17.87" stroke-linecap="butt"/>""");

    // Fluent's spinner is a component, not an icon: a faint ring with a quarter arc, turning.
    private static readonly IconGlyph Spinner = Stroke(2, """<circle cx="12" cy="12" r="9" stroke-opacity=".3"/><path d="M12 3a9 9 0 0 1 9 9"/>""", spins: true);

    private static readonly Dictionary<IconName, IconGlyph> Glyphs = new()
    {
        [IconName.Dashboard] = Grid,
        [IconName.Pods] = TwoPods,
        [IconName.Pod] = OnePod,
        [IconName.SoundCards] = DeviceEq,
        [IconName.Settings] = Settings,
        [IconName.Microphone] = Mic,
        [IconName.MicrophoneMuted] = MicOff,
        [IconName.Speaker] = Speaker2,
        [IconName.SpeakerMuted] = SpeakerMute,
        [IconName.StatusOk] = Checkmark,
        [IconName.StatusIdle] = Subtract,
        [IconName.Handshaking] = Spinner,
        [IconName.FirmwareUpdating] = Spinner,
        [IconName.InLoader] = DeveloperBoard,
        [IconName.Warning] = Warning,
        [IconName.Error] = ErrorCircle,
        [IconName.NotFound] = QuestionCircle,
        [IconName.Offline] = PlugDisconnected,
        [IconName.CardUnavailable] = PlugDisconnected,
        [IconName.ServiceDisconnected] = PlugDisconnected,
        [IconName.Saved] = Checkmark,
        [IconName.DevNote] = Code,
        [IconName.Unpaired] = LinkOff,
        [IconName.PairCard] = Add,
        [IconName.Rescan] = ArrowClockwise,
        [IconName.CreatePod] = CreatePodGlyph,
        [IconName.ReconnectPod] = ArrowSync,
        [IconName.Reconnecting] = ArrowSync,
        [IconName.RestartPending] = ArrowClockwise,
        [IconName.ResetToDefault] = ArrowReset,
        [IconName.Search] = Search,
        [IconName.Dismiss] = Dismiss,
        [IconName.Notifications] = Alert,
        [IconName.NotificationsActive] = AlertFilled,
        [IconName.Link] = ChevronCircleRight,
        [IconName.Back] = ChevronLeft,
        [IconName.OpenDetail] = ChevronRight,
        [IconName.Firmware] = DeveloperBoard,
        [IconName.Info] = InfoCircle,
        [IconName.Copy] = CopyGlyph,
        [IconName.OpenFolder] = FolderOpen,
        [IconName.OpenExternal] = Open,
        [IconName.ChevronLeft] = ChevronLeft,
        [IconName.ChevronRight] = ChevronRight,
        [IconName.ChevronUp] = ChevronUp,
        [IconName.ChevronDown] = ChevronDown,
        [IconName.WindowMinimize] = Subtract,
        [IconName.WindowMaximize] = Square,
        [IconName.WindowRestore] = SquareMultiple,
        [IconName.WindowClose] = Dismiss,
        [IconName.Terminal] = WindowConsole,
        [IconName.TraceClear] = Delete,
        [IconName.TraceClose] = Dismiss,
        [IconName.DockBottom] = PanelBottom,
        [IconName.DockRight] = PanelRight,
        [IconName.DockWindow] = WindowNew,
    };

    public IconGlyph Get(IconName name) => Glyphs[name];

    private static IconGlyph Fill(int grid, string markup) => new($"0 0 {grid} {grid}", IconPaint.Fill, markup);

    private static IconGlyph Stroke(double width, string markup, bool spins = false) =>
        new("0 0 24 24", IconPaint.Stroke, markup, width, spins);
}
