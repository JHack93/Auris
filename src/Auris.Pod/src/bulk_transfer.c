#include "bulk_transfer.h"

#include <stdbool.h>
#include <string.h>

#include "pico/time.h"

#include "auris_link.h"
#include "auris_protocol.h"
#include "control_link.h"
#include "tunable_set.h"
#include "tunables.h"

typedef enum
{
    PHASE_IDLE = 0,
    PHASE_RECEIVING, // a TunablesSet's payload is arriving; the Pod is in its waiting state
    PHASE_DRAINING,  // a refused transfer's payload is arriving, to be thrown away
    PHASE_REPLYING,  // the reply is going out, one packet per host read
} phase_t;

static pod_state_t *s_state;
static phase_t s_phase;
static absolute_time_t s_deadline;

// The transfer being received.
static uint8_t s_rx_kind;
static uint16_t s_rx_seq;
static uint32_t s_rx_crc;
static uint32_t s_rx_expected;
static uint32_t s_rx_len;
static uint8_t s_rx[AURIS_TUNABLES_SET_MAX_LENGTH];

// The reply going out. `s_reply_ends_wait` is set for a reply that closes a waiting state, so its
// delivery hands over to control_link's wait for the StateSync.
static uint8_t s_tx[AURIS_BULK_HEADER_SIZE + AURIS_TUNABLES_ECHO_MAX_LENGTH];
static uint32_t s_tx_len;
static uint32_t s_tx_sent;
static bool s_reply_ends_wait;

// ---------------------------------------------------------------------------------------------

// CRC-32 as zlib computes it (reflected, polynomial 0xEDB88320). Bitwise rather than table-driven:
// a payload is at most a few hundred bytes, once per transfer, so 1 KB of table buys nothing.
static uint32_t crc32(const uint8_t *data, uint32_t len)
{
    uint32_t crc = 0xFFFFFFFFu;
    for (uint32_t i = 0; i < len; i++)
    {
        crc ^= data[i];
        for (int bit = 0; bit < 8; bit++)
        {
            crc = (crc >> 1) ^ (0xEDB88320u & (0u - (crc & 1u)));
        }
    }
    return ~crc;
}

static uint16_t read_u16(const uint8_t *p)
{
    return (uint16_t)(p[0] | (p[1] << 8));
}

static uint32_t read_u32(const uint8_t *p)
{
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static void write_u16(uint8_t *p, uint16_t v)
{
    p[0] = (uint8_t)v;
    p[1] = (uint8_t)(v >> 8);
}

static void write_u32(uint8_t *p, uint32_t v)
{
    p[0] = (uint8_t)v;
    p[1] = (uint8_t)(v >> 8);
    p[2] = (uint8_t)(v >> 16);
    p[3] = (uint8_t)(v >> 24);
}

static void restart_clock(uint16_t timeout_ms)
{
    s_deadline = make_timeout_time_ms(timeout_ms);
}

// Leaves the waiting state, if the transfer had entered it. `replied`: the reply reached the host,
// so Service owes a StateSync now; otherwise the transfer failed and the Pod asks for one.
static void end_wait(bool replied)
{
    if (!s_state->transfer_busy)
    {
        return;
    }
    pod_state_set_transfer_busy(s_state, 0);
    control_link_on_transfer_end(replied);
}

// ---------------------------------------------------------------------------------------------
// Replying
// ---------------------------------------------------------------------------------------------

// Hands the host the next packet, or finishes once it has read the last. Runs when a reply starts
// and again as each packet completes — and also when a packet left in flight by an earlier, timed-out
// reply finally completes, which is what lets this reply start behind it (auris_link.h: no abort).
static void send_next(void)
{
    if (s_phase != PHASE_REPLYING || auris_link_data_tx_busy())
    {
        return;
    }
    if (s_tx_sent >= s_tx_len)
    {
        s_phase = PHASE_IDLE;
        if (s_reply_ends_wait)
        {
            end_wait(true);
        }
        return;
    }
    const uint32_t left = s_tx_len - s_tx_sent;
    const uint16_t chunk = (uint16_t)(left < AURIS_BULK_PACKET_SIZE ? left : AURIS_BULK_PACKET_SIZE);
    if (auris_link_data_send(s_tx + s_tx_sent, chunk))
    {
        s_tx_sent += chunk;
        restart_clock(pod_tunables()->bulk_send_timeout_ms);
    }
}

// Writes the header for a reply whose payload is already at s_tx + header, and starts sending it.
static void start_reply(uint8_t kind, uint8_t status, uint32_t payload_len, bool ends_wait)
{
    uint8_t *h = s_tx;
    h[0] = kind;
    h[1] = status;
    write_u16(h + 2, s_rx_seq);
    write_u32(h + 4, payload_len);
    write_u32(h + 8, crc32(s_tx + AURIS_BULK_HEADER_SIZE, payload_len));

    s_tx_len = AURIS_BULK_HEADER_SIZE + payload_len;
    s_tx_sent = 0;
    s_reply_ends_wait = ends_wait;
    s_phase = PHASE_REPLYING;
    restart_clock(pod_tunables()->bulk_send_timeout_ms);
    send_next();
}

// The tunables echo: the whole adopted table whatever the verdict, so Service always learns what the
// Pod is running on.
static void reply_echo(uint8_t status, bool ends_wait)
{
    start_reply(AURIS_BULK_KIND_TUNABLES_ECHO, status, tunable_set_write_echo(s_tx + AURIS_BULK_HEADER_SIZE),
                ends_wait);
}

// ---------------------------------------------------------------------------------------------
// Receiving
// ---------------------------------------------------------------------------------------------

static void finish_receive(void)
{
    uint8_t status = AURIS_BULK_STATUS_BAD_CRC;
    if (crc32(s_rx, s_rx_len) == s_rx_crc)
    {
        status = tunable_set_apply(s_rx, s_rx_len);
    }
    reply_echo(status, true);
}

// A refused transfer's answer, held until its payload has been read and thrown away: one phase at a
// time, and Service reads the reply only once it has sent everything anyway.
static uint8_t s_refusal_kind;
static uint8_t s_refusal_status;

static void send_refusal(void)
{
    if (s_refusal_kind == AURIS_BULK_KIND_TUNABLES_ECHO)
    {
        reply_echo(s_refusal_status, false);
        return;
    }
    start_reply(s_refusal_kind, s_refusal_status, 0, false);
}

// Answers a transfer at its header, with no waiting state. `carried` bytes of its payload came with
// the header; the rest, if any, is read and discarded first.
static void refuse(uint8_t reply_kind, uint8_t status, uint32_t declared, uint32_t carried)
{
    s_refusal_kind = reply_kind;
    s_refusal_status = status;
    if (declared <= carried)
    {
        send_refusal();
        return;
    }
    s_rx_expected = declared - carried;
    s_phase = PHASE_DRAINING;
    restart_clock(pod_tunables()->bulk_receive_timeout_ms);
}

static void on_header(const uint8_t *data, uint32_t len)
{
    // Shorter than a header: nothing to answer, not even a seq. Service's own timeout covers it.
    if (len < AURIS_BULK_HEADER_SIZE)
    {
        return;
    }
    s_rx_kind = data[0];
    s_rx_seq = read_u16(data + 2);
    const uint32_t length = read_u32(data + 4);
    s_rx_crc = read_u32(data + 8);
    const uint32_t carried = len - AURIS_BULK_HEADER_SIZE;

    if (s_rx_kind != AURIS_BULK_KIND_TUNABLES_SET)
    {
        // A reply's kind is its request's | 0x80, with no payload.
        refuse((uint8_t)(s_rx_kind | 0x80u), AURIS_BULK_STATUS_UNSUPPORTED, length, carried);
        return;
    }
    if (length > AURIS_TUNABLES_SET_MAX_LENGTH || carried > length)
    {
        refuse(AURIS_BULK_KIND_TUNABLES_ECHO, AURIS_BULK_STATUS_BAD_LENGTH, length, carried);
        return;
    }

    // The transfer is real: normal operation stops here, a gesture in progress included.
    control_link_on_transfer_begin();
    pod_state_set_transfer_busy(s_state, 1);

    memcpy(s_rx, data + AURIS_BULK_HEADER_SIZE, carried);
    s_rx_len = carried;
    s_rx_expected = length;
    if (s_rx_len == s_rx_expected)
    {
        finish_receive();
        return;
    }
    s_phase = PHASE_RECEIVING;
    restart_clock(pod_tunables()->bulk_receive_timeout_ms);
}

static void on_packet(const uint8_t *data, uint32_t len, void *ctx)
{
    (void)ctx;
    switch (s_phase)
    {
    case PHASE_RECEIVING:
        if (len > s_rx_expected - s_rx_len)
        {
            // More than the header declared: the stream cannot be what Service meant.
            reply_echo(AURIS_BULK_STATUS_BAD_LENGTH, true);
            return;
        }
        memcpy(s_rx + s_rx_len, data, len);
        s_rx_len += len;
        if (s_rx_len == s_rx_expected)
        {
            finish_receive();
            return;
        }
        restart_clock(pod_tunables()->bulk_receive_timeout_ms);
        return;

    case PHASE_DRAINING:
        if (len >= s_rx_expected)
        {
            s_phase = PHASE_IDLE;
            send_refusal();
            return;
        }
        s_rx_expected -= len;
        restart_clock(pod_tunables()->bulk_receive_timeout_ms);
        return;

    case PHASE_REPLYING:
        // Service has given up on the reply and started again; the new transfer takes over. A packet
        // of the old reply may still be in flight, and goes out first (send_next).
        if (s_reply_ends_wait)
        {
            end_wait(false);
        }
        s_phase = PHASE_IDLE;
        break;

    case PHASE_IDLE:
        break;
    }

    // A transfer opens only in a live session with the bus up: anything else is not addressed to it.
    if (s_state->link_state != POD_LINK_ACTIVE || s_state->bus_suspended)
    {
        return;
    }
    on_header(data, len);
}

static void on_packet_read(void *ctx)
{
    (void)ctx;
    send_next();
}

// ---------------------------------------------------------------------------------------------

void bulk_transfer_init(pod_state_t *state)
{
    s_state = state;
    s_phase = PHASE_IDLE;
    tunable_set_init();
    auris_link_set_data_handlers(on_packet, on_packet_read, NULL);
}

void bulk_transfer_abort(void)
{
    s_phase = PHASE_IDLE;
    pod_state_set_transfer_busy(s_state, 0);
}

void bulk_transfer_poll(pod_state_t *state)
{
    if (s_phase == PHASE_IDLE)
    {
        return;
    }

    // The session or the bus went away under the transfer (a suspend, a new mount, a dead Service,
    // the loader): there is nobody left to answer or to ask.
    if (state->link_state != POD_LINK_ACTIVE || state->bus_suspended)
    {
        bulk_transfer_abort();
        return;
    }

    // Core 0 is woken at least every 500 ms by the watchdog nudge (docs/pod/03-multicore.md §3.4), so a
    // deadline is noticed at most that late — as for the resync waits in control_link.c.
    if (absolute_time_diff_us(get_absolute_time(), s_deadline) > 0)
    {
        return;
    }

    const phase_t phase = s_phase;
    s_phase = PHASE_IDLE;
    switch (phase)
    {
    case PHASE_DRAINING:
        // The rest of a refused payload never came; the refusal still answers the header.
        send_refusal();
        break;
    case PHASE_RECEIVING:
        end_wait(false);
        break;
    case PHASE_REPLYING:
        if (s_reply_ends_wait)
        {
            end_wait(false);
        }
        break;
    case PHASE_IDLE:
        break;
    }
}
