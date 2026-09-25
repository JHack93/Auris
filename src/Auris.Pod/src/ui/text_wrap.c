#include "ui/text_wrap.h"

#include <string.h>

// The longest input accepted: TEXT_WRAP_MAX_OUT less the hyphen, the newline, "..." and the NUL.
#define MAX_IN (TEXT_WRAP_MAX_OUT - 6)

// Separators after which a line may end, the separator staying on the first line. A space is
// handled apart: it is dropped at the break rather than kept.
#define KEPT_SEPARATORS "-_./,"

typedef enum
{
    CP_OTHER = 0, // digits, symbols, spaces — never part of a syllable break
    CP_VOWEL,
    CP_CONSONANT,
} cp_class_t;

typedef struct
{
    uint8_t line1_end;   // bytes of `text` on the first line
    uint8_t line2_start; // first byte of `text` on the second line
    uint8_t hyphen;      // 1 if a '-' is appended to the first line
    lv_coord_t score;    // |w1 - w2|, lower is better balanced
    uint8_t valid;
} candidate_t;

static lv_coord_t width_of(const char *s, size_t len, const lv_font_t *font)
{
    return lv_txt_get_width(s, (uint32_t)len, font, 0, LV_TEXT_FLAG_NONE);
}

static uint8_t is_lead_byte(uint8_t b)
{
    return (uint8_t)((b & 0xC0u) != 0x80u);
}

// Language-neutral on purpose: a user-typed name may be in any language, and real hyphenation
// needs a dictionary per language that does not fit on this device. Any non-ASCII character is
// counted as a vowel, because in the Latin scripts the fonts can draw, the accented letters that
// appear in names (à è é ì ò ù ...) are overwhelmingly vowels; the rare accented consonant (ñ, ç)
// only makes a break slightly less natural, never wrong enough to matter.
static cp_class_t classify(const char *s)
{
    const uint8_t c = (uint8_t)s[0];
    if (c >= 0x80u)
    {
        return CP_VOWEL;
    }
    const char lower = (char)((c >= 'A' && c <= 'Z') ? c + ('a' - 'A') : c);
    if (lower < 'a' || lower > 'z')
    {
        return CP_OTHER;
    }
    return strchr("aeiouy", lower) != NULL ? CP_VOWEL : CP_CONSONANT;
}

static char lower_ascii(char c)
{
    return (char)((c >= 'A' && c <= 'Z') ? c + ('a' - 'A') : c);
}

// Two consonants that stay together at the start of a syllable in most Latin-script languages:
// anything followed by 'h' (ch, gh, ph, sh, th), and a stop or 'f'/'v' followed by 'l' or 'r'
// (bl, br, cr, pl, tr ...). Splitting them is what makes a break read as wrong.
static uint8_t inseparable(char first, char second)
{
    first = lower_ascii(first);
    second = lower_ascii(second);
    if (second == 'h')
    {
        return 1;
    }
    return (uint8_t)((second == 'l' || second == 'r') && strchr("bcdfgkptv", first) != NULL);
}

// Measures the two lines a candidate describes and marks whether both fit.
static void evaluate(const char *text, const lv_font_t *font, lv_coord_t max_width, candidate_t *c)
{
    const size_t len = strlen(text);
    if (c->line1_end == 0 || c->line2_start >= len)
    {
        c->valid = 0;
        return;
    }

    char line1[MAX_IN + 2];
    memcpy(line1, text, c->line1_end);
    size_t line1_len = c->line1_end;
    if (c->hyphen)
    {
        line1[line1_len++] = '-';
    }

    const lv_coord_t w1 = width_of(line1, line1_len, font);
    const lv_coord_t w2 = width_of(text + c->line2_start, len - c->line2_start, font);
    c->valid = (uint8_t)(w1 <= max_width && w2 <= max_width);
    c->score = (lv_coord_t)(w1 > w2 ? w1 - w2 : w2 - w1);
}

static void keep_best(candidate_t *best, const candidate_t *c)
{
    if (c->valid && (!best->valid || c->score < best->score))
    {
        *best = *c;
    }
}

static uint8_t emit(const char *text, const candidate_t *c, char *out)
{
    size_t n = 0;
    memcpy(out, text, c->line1_end);
    n += c->line1_end;
    if (c->hyphen)
    {
        out[n++] = '-';
    }
    out[n++] = '\n';
    const size_t rest = strlen(text) - c->line2_start;
    memcpy(out + n, text + c->line2_start, rest);
    out[n + rest] = '\0';
    return 2;
}

uint8_t text_wrap_two_lines(const char *text, const lv_font_t *font, lv_coord_t max_width, char *out)
{
    size_t len = strlen(text);
    if (len > MAX_IN)
    {
        len = MAX_IN; // cannot happen from the wire (24 bytes); cut on a character boundary anyway
        while (len > 0 && !is_lead_byte((uint8_t)text[len]))
        {
            len--;
        }
    }

    char in[MAX_IN + 1];
    memcpy(in, text, len);
    in[len] = '\0';

    if (width_of(in, len, font) <= max_width)
    {
        memcpy(out, in, len + 1);
        return 1;
    }

    // Code-point starts, so no break ever lands inside a multi-byte character.
    uint8_t starts[MAX_IN + 1];
    size_t count = 0;
    for (size_t i = 0; i < len; i++)
    {
        if (is_lead_byte((uint8_t)in[i]))
        {
            starts[count++] = (uint8_t)i;
        }
    }

    // 1. Separators: a space (dropped) or one of KEPT_SEPARATORS (kept on the first line).
    candidate_t best_sep = {0};
    for (size_t i = 1; i < len; i++)
    {
        candidate_t c = {0};
        if (in[i] == ' ')
        {
            size_t end = i;
            while (end > 0 && in[end - 1] == ' ')
            {
                end--;
            }
            size_t start = i;
            while (start < len && in[start] == ' ')
            {
                start++;
            }
            c.line1_end = (uint8_t)end;
            c.line2_start = (uint8_t)start;
        }
        else if (strchr(KEPT_SEPARATORS, in[i - 1]) != NULL) // in[i - 1] is never the NUL strchr would also match
        {
            c.line1_end = (uint8_t)i;
            c.line2_start = (uint8_t)i;
        }
        else
        {
            continue;
        }
        evaluate(in, font, max_width, &c);
        keep_best(&best_sep, &c);
    }
    if (best_sep.valid)
    {
        return emit(in, &best_sep, out);
    }

    // 2. Syllables, by a rule that holds reasonably across Latin-script languages: break before a
    //    single consonant between two vowels (mi-cro, sta-zio-ne), or between two consonants that
    //    are not an inseparable cluster (uf-fi-cio, can-to). Never leave fewer than two letters of
    //    the word on either side, never split a digit run.
    candidate_t best_syl = {0};
    for (size_t k = 1; k + 1 < count; k++)
    {
        const char *prev = in + starts[k - 1];
        const char *cur = in + starts[k];
        const char *next = in + starts[k + 1];
        const cp_class_t a = classify(prev);
        const cp_class_t b = classify(cur);
        const cp_class_t n = classify(next);

        const uint8_t v_cv = (uint8_t)(a == CP_VOWEL && b == CP_CONSONANT && n == CP_VOWEL);
        const uint8_t c_c = (uint8_t)(a == CP_CONSONANT && b == CP_CONSONANT && !inseparable(*prev, *cur));
        // A vowel, then a cluster that stays together, then a vowel: the cluster opens the next
        // syllable (mi-cro, ta-vo-lo), so the break goes before it.
        const uint8_t v_cluster = (uint8_t)(a == CP_VOWEL && b == CP_CONSONANT && n == CP_CONSONANT
                                            && inseparable(*cur, *next) && k + 2 < count
                                            && classify(in + starts[k + 2]) == CP_VOWEL);
        if (!v_cv && !c_c && !v_cluster)
        {
            continue;
        }

        // Letters of this word on each side of the break.
        size_t before = 0;
        for (size_t j = k; j > 0 && classify(in + starts[j - 1]) != CP_OTHER; j--)
        {
            before++;
        }
        size_t after = 0;
        for (size_t j = k; j < count && classify(in + starts[j]) != CP_OTHER; j++)
        {
            after++;
        }
        if (before < 2 || after < 2)
        {
            continue;
        }

        candidate_t c = {.line1_end = starts[k], .line2_start = starts[k], .hyphen = 1};
        evaluate(in, font, max_width, &c);
        keep_best(&best_syl, &c);
    }
    if (best_syl.valid)
    {
        return emit(in, &best_syl, out);
    }

    // 3. Anywhere between two characters, hyphenated — a word with no syllable break (a digit run,
    //    a code), still balanced like the tiers above.
    candidate_t best_any = {0};
    for (size_t k = 1; k < count; k++)
    {
        candidate_t c = {.line1_end = starts[k], .line2_start = starts[k], .hyphen = 1};
        evaluate(in, font, max_width, &c);
        keep_best(&best_any, &c);
    }
    if (best_any.valid)
    {
        return emit(in, &best_any, out);
    }

    // 4. Two lines cannot hold it at all (24 of the widest glyphs): as much as fits on the first
    //    line, hyphenated, and the rest ellipsized. A guard, not a case anyone should normally see.
    size_t cut = 0;
    for (size_t k = 1; k < count; k++)
    {
        char line1[MAX_IN + 2];
        memcpy(line1, in, starts[k]);
        line1[starts[k]] = '-';
        if (width_of(line1, starts[k] + 1u, font) > max_width)
        {
            break;
        }
        cut = starts[k];
    }
    if (cut == 0)
    {
        cut = count > 1 ? starts[1] : len;
    }

    size_t n = 0;
    memcpy(out, in, cut);
    n += cut;
    out[n++] = '-';
    out[n++] = '\n';

    size_t rest = len - cut;
    while (rest > 0)
    {
        char line2[MAX_IN + 4];
        memcpy(line2, in + cut, rest);
        const uint8_t shortened = (uint8_t)(rest < len - cut);
        size_t line2_len = rest;
        if (shortened)
        {
            memcpy(line2 + line2_len, "...", 3);
            line2_len += 3;
        }
        if (width_of(line2, line2_len, font) <= max_width)
        {
            memcpy(out + n, line2, line2_len);
            n += line2_len;
            break;
        }
        do
        {
            rest--;
        } while (rest > 0 && !is_lead_byte((uint8_t)in[cut + rest]));
    }
    out[n] = '\0';
    return 2;
}
