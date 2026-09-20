#include "ui/debug_screen.h"

#include "pico/time.h"

#include "auris_protocol.h"
#include "ipc/diag_mailbox.h"
#include "ipc/events.h"
#include "ipc/state_mailbox.h"
#include "pod_state.h" // pod_link_state_t — the snapshot carries it as a plain uint8_t
#include "ui/text_panel.h"
#if POD_SETTINGS_READOUT
#include "pod_settings.h"
#endif

#define LINE_CAP (TEXT_PANEL_COLS + 1)

// The distinction the whole screen exists to make. Four of the five look-alike silent states are
// link states and are named here; the fifth (orphaned/audio-unavailable) is the FLG row, and the
// sixth case the campaign turned up — Service alive but never answering — is the SYN row. From
// the host all of those are "the Pod went quiet"; here they are six different words.
static const char *link_name(uint8_t link_state)
{
    switch ((pod_link_state_t)link_state)
    {
    case POD_LINK_WAITING_HANDSHAKE:
        return "WAIT";
    case POD_LINK_ACTIVE:
        return "ACTIVE";
    case POD_LINK_REJECTED:
        return "REJECT";
    case POD_LINK_SERVICE_UNAVAILABLE:
        return "NO SVC";
    default:
        return "?";
    }
}

static uint16_t link_color(uint8_t link_state)
{
    switch ((pod_link_state_t)link_state)
    {
    case POD_LINK_ACTIVE:
        return TEXT_GREEN;
    case POD_LINK_WAITING_HANDSHAKE:
        return TEXT_AMBER;
    default:
        return TEXT_RED;
    }
}

static const char *sync_name(uint8_t sync_state)
{
    switch ((pod_sync_state_t)sync_state)
    {
    case POD_SYNC_CONFIRMED:
        return "CONFIRMED";
    case POD_SYNC_PENDING:
        return "PENDING";
    case POD_SYNC_UNANSWERED:
        return "UNANSWERED";
    default:
        return "?";
    }
}

static uint16_t sync_color(uint8_t sync_state)
{
    switch ((pod_sync_state_t)sync_state)
    {
    case POD_SYNC_CONFIRMED:
        return TEXT_GREEN;
    case POD_SYNC_PENDING:
        return TEXT_AMBER;
    default:
        return TEXT_RED;
    }
}

static const char *msg_name(uint8_t id)
{
    switch (id)
    {
    case 0:
        return "NONE";
    case AURIS_MSG_HANDSHAKE_REQUEST:
        return "HS REQ";
    case AURIS_MSG_STATE_SYNC:
        return "SYNC";
    case AURIS_MSG_SET_VOLUME:
        return "SET VOL";
    case AURIS_MSG_SET_MUTE:
        return "SET MUTE";
    case AURIS_MSG_HANDSHAKE_REJECTED:
        return "HS REJ";
    case AURIS_MSG_AUDIO_NAME:
        return "NAME";
    case AURIS_MSG_SERVICE_STOPPING:
        return "STOPPING";
    default:
        return "?";
    }
}

void debug_screen_init(void (*beat)(void))
{
    text_panel_init(beat);
}

void debug_screen_tick(void)
{
    pod_render_state_event_t state;
    pod_diag_event_t diag;
    pod_state_mailbox_read(&state);
    pod_diag_mailbox_read(&diag);

    char line[LINE_CAP];
    uint8_t n;

    // 0 — link state.
    n = text_append_str(line, 0, TEXT_PANEL_COLS, "LNK ");
    n = text_append_str(line, n, TEXT_PANEL_COLS, link_name(state.link_state));
    line[n] = '\0';
    text_panel_set_row(0, line, link_color(state.link_state));

    // 1 — how far the Pod trusts its own mirror (§2.8). Independent of the row above on purpose:
    // the link can be perfectly healthy while this says UNANSWERED, and that pair of readings is
    // precisely the case that looks healthy from the host while every gesture is reverted.
    n = text_append_str(line, 0, TEXT_PANEL_COLS, "SYN ");
    n = text_append_str(line, n, TEXT_PANEL_COLS, sync_name(state.sync_state));
    line[n] = '\0';
    text_panel_set_row(1, line, sync_color(state.sync_state));

    // 2 — availability, and the row that separates three of the five look-alike states. It keys
    // on flags_known, NOT on flags being zero: between Handshake and the first StateSync the Pod
    // has been told nothing, which is a different fact from being told it is orphaned, and both
    // carry flags == 0 (§6.5 of the Service doc).
    //
    // Once told, the P/A/C digits are shown for every combination rather than being named, so
    // "P0 A0" (orphaned) and "P1 A0" (paired, audio endpoint absent) stay visibly different —
    // they are two separate rows of §6.2 and two separate reasons the Pod goes quiet.
    if (!state.flags_known)
    {
        text_panel_set_row(2, "FLG NOT TOLD", TEXT_AMBER);
    }
    else
    {
        n = text_append_str(line, 0, TEXT_PANEL_COLS, "FLG P");
        n = text_append_char(line, n, TEXT_PANEL_COLS,
                             (state.flags & AURIS_STATE_SYNC_FLAGS_PAIRED) ? '1' : '0');
        n = text_append_str(line, n, TEXT_PANEL_COLS, " A");
        n = text_append_char(line, n, TEXT_PANEL_COLS,
                             (state.flags & AURIS_STATE_SYNC_FLAGS_AUDIO_AVAILABLE) ? '1' : '0');
        n = text_append_str(line, n, TEXT_PANEL_COLS, " C");
        n = text_append_char(line, n, TEXT_PANEL_COLS, state.controllable ? '1' : '0');
        line[n] = '\0';
        text_panel_set_row(2, line, state.controllable ? TEXT_GREEN : TEXT_RED);
    }

    // 3 — the CONFIRMED values, never the provisional ones. Core 1's displayed value lives with
    // the simulator; showing it here would re-merge the two numbers §2.8 exists to keep apart.
    n = text_append_str(line, 0, TEXT_PANEL_COLS, "VOL ");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, state.volume);
    n = text_append_str(line, n, TEXT_PANEL_COLS, " M");
    n = text_append_char(line, n, TEXT_PANEL_COLS, state.muted ? '1' : '0');
    line[n] = '\0';
    text_panel_set_row(3, line, TEXT_WHITE);

    // 4 — confirmations seen, and uptime. Uptime is the reboot detector: the watchdog restarting
    // the Pod mid-test is otherwise invisible, and it has happened (§3.4's long-sleep trap).
    n = text_append_str(line, 0, TEXT_PANEL_COLS, "SEQ ");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, state.confirm_seq);
    n = text_append_str(line, n, TEXT_PANEL_COLS, " UP ");
    // From the 64-bit microsecond clock, not to_ms_since_boot(): that returns uint32_t and wraps
    // at ~49.7 days, which on this row would read as a reboot that never happened - the precise
    // thing the row exists to detect. 64 bits pushes the wrap past any plausible service life.
    n = text_append_u32(line, n, TEXT_PANEL_COLS, (uint32_t)(to_us_since_boot(get_absolute_time()) / 1000000u));
    line[n] = '\0';
    text_panel_set_row(4, line, TEXT_GREY);

    // 5 — last inbound message.
    n = text_append_str(line, 0, TEXT_PANEL_COLS, "RX ");
    n = text_append_str(line, n, TEXT_PANEL_COLS, msg_name(diag.last_rx_id));
    line[n] = '\0';
    text_panel_set_row(5, line, TEXT_WHITE);

    // 6 — inbound count and the TX drop counter. The drop counter is the headline number of the
    // whole screen: the one firmware bug found on hardware so far WAS a dropped frame, diagnosed
    // by inference because nothing could read this value. Red the moment it leaves zero.
    n = text_append_str(line, 0, TEXT_PANEL_COLS, "RXN ");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.rx_count);
    // "DRP <this session>/<since boot>". Two numbers because they answer different questions and
    // Phase 5 needed both at once: a fresh session inherits the previous one's total, so the
    // since-boot figure alone cannot say whether THIS session is healthy - a new session opened
    // reading DRP 135 during the campaign. Resetting it instead would have been worse: those 135
    // were a dying host's, read only after reconnecting, and they are what showed the dead-host
    // budget to be a frame budget rather than a time one. Red keys on the session count; a stale
    // inherited total is history, not an alarm.
    n = text_append_str(line, n, TEXT_PANEL_COLS, " DRP ");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.tx_dropped_session);
    n = text_append_char(line, n, TEXT_PANEL_COLS, '/');
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.tx_dropped);
    line[n] = '\0';
    text_panel_set_row(6, line,
                       diag.tx_dropped_session ? TEXT_RED
                       : diag.tx_dropped       ? TEXT_AMBER
                                               : TEXT_WHITE);

    // 7 — delivery. PND is what both §2.8 waits are keyed on, and STL is the stall clock behind
    // SERVICE_UNAVAILABLE — so this row shows the raw input to two decisions taken elsewhere.
    n = text_append_str(line, 0, TEXT_PANEL_COLS, "PND ");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.tx_pending);
    n = text_append_str(line, n, TEXT_PANEL_COLS, " STL ");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.tx_stall_ms);
    line[n] = '\0';
    text_panel_set_row(7, line, diag.tx_stall_ms ? TEXT_AMBER : TEXT_WHITE);

#if POD_FLASH_STRESS
    // 8 — TEMPORARY: the flash sweep replaces BRK/RSY for this build only
    // (storage/flash_stress.h). This is the row worth giving up, because the bracket indicator's
    // job during the sweep is done better elsewhere: an injected set-volume that comes back to the
    // bench as a complete bracket proves the whole cross-core path survived, which a flag on the
    // panel cannot. Row 4's UP stays where it is - it is the reboot detector, and a reboot is the
    // failure this test is hunting.
    {
        // "<phase> [index] E<errors> C<ms-per-commit>", inside 16 columns. The sector TOTAL is
        // deliberately not shown - it is a compile-time 2048 (storage/flash_stress.h) and the
        // column it would cost is better spent on C, which is the number this run exists to
        // produce. Same reasoning as row 9's ring capacity.
        static const char *const phase_name[] = {"W ", "V ", "S ", "DONE"};
        n = text_append_str(line, 0, TEXT_PANEL_COLS,
                            phase_name[diag.stress_phase < 4 ? diag.stress_phase : 3]);
        // Index shown for all three working phases, including the settings journal probe - its
        // whole point is doing hundreds of saves, so a count is the only way to see it progress.
        if (diag.stress_phase < 3)
        {
            n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.stress_index);
        }
        n = text_append_str(line, n, TEXT_PANEL_COLS, " E");
        n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.stress_errors);
        if (diag.stress_ms_per_commit)
        {
            n = text_append_str(line, n, TEXT_PANEL_COLS, " C");
            n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.stress_ms_per_commit);
        }
        line[n] = '\0';
        text_panel_set_row(8, line, diag.stress_errors ? TEXT_RED : TEXT_WHITE);
    }
#elif POD_SETTINGS_READOUT
    // 8 — TEMPORARY: the settings actually loaded from flash at boot, in place of BRK/RSY.
    //
    // This exists to answer the one thing firmware cannot prove about itself - that a record
    // survives an actual loss of power, and a firmware update (§9.1's claim that a UF2 flash only
    // erases the sectors the image covers). The stress harness leaves its last record behind
    // deliberately; this build reads it back without writing anything at all.
    //
    // Safe to read from Core 1 with no mailbox: pod_settings_init() runs before
    // multicore_launch_core1(), and in this build nothing ever mutates the values afterwards.
    //
    // T is the idle timeout, shown first because the harness makes it unique per save - it is the
    // field that distinguishes "the LATEST record survived" from "some record survived".
    {
        const pod_settings_values_t *s = pod_settings();
        n = text_append_str(line, 0, TEXT_PANEL_COLS, "T");
        n = text_append_u32(line, n, TEXT_PANEL_COLS, s->idle_dim_timeout_s);
        n = text_append_str(line, n, TEXT_PANEL_COLS, " B");
        n = text_append_u32(line, n, TEXT_PANEL_COLS, s->brightness);
        n = text_append_str(line, n, TEXT_PANEL_COLS, " O");
        n = text_append_u32(line, n, TEXT_PANEL_COLS, s->orientation);
        n = text_append_str(line, n, TEXT_PANEL_COLS, " L");
        n = text_append_u32(line, n, TEXT_PANEL_COLS, s->language_id);
        line[n] = '\0';
        text_panel_set_row(8, line, TEXT_WHITE);
    }
#else
    // 8 — bracket open, and which resync phase is armed (0 idle, 1 waiting for Service's own
    // resync, 2 waiting for an answer to a direct question).
    n = text_append_str(line, 0, TEXT_PANEL_COLS, "BRK ");
    n = text_append_char(line, n, TEXT_PANEL_COLS, diag.bracket_open ? '1' : '0');
    n = text_append_str(line, n, TEXT_PANEL_COLS, " RSY ");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.resync_phase);
    line[n] = '\0';
    text_panel_set_row(8, line, TEXT_WHITE);
#endif

    // 9 — ring occupancy, the other quantity Phase 5 needs and nothing can currently read
    // (§3.5's still-open overflow policy). Amber past half full: a ring that is merely deep is
    // uninteresting, a ring that is filling is the story.
    // "R<live intent>/<live inject> P<peak>/<peak> D<pushes dropped>". Capacity no longer has a
    // column of its own — it is a compile-time 16 and the peaks are read against it — because the
    // peaks had to fit, and they are what the row is now for. Phase 5 showed why: under sustained
    // load the live pair read 0/0 for an entire run, since the screen samples on its tick and a
    // ring that fills and drains between two ticks is invisible to it. The live pair still answers
    // "is it backing up right now"; only the peaks answer §3.5.
    n = text_append_str(line, 0, TEXT_PANEL_COLS, "R");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.intent_used);
    n = text_append_char(line, n, TEXT_PANEL_COLS, '/');
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.inject_used);
    n = text_append_str(line, n, TEXT_PANEL_COLS, " P");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.intent_peak);
    n = text_append_char(line, n, TEXT_PANEL_COLS, '/');
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.inject_peak);
    n = text_append_str(line, n, TEXT_PANEL_COLS, " D");
    n = text_append_u32(line, n, TEXT_PANEL_COLS, diag.ring_dropped);
    line[n] = '\0';

    // A dropped push is an event that no longer exists, so it outranks depth: red for that, amber
    // for a peak that got past half, grey only when the rings were never under real pressure.
    const uint16_t half = (uint16_t)(diag.ring_capacity / 2u);
    text_panel_set_row(9, line,
                       diag.ring_dropped ? TEXT_RED
                       : (diag.intent_peak > half || diag.inject_peak > half) ? TEXT_AMBER
                                                                              : TEXT_GREY);

    text_panel_flush();
}
