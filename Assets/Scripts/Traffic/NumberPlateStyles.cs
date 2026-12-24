using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// What a country's number plates look like: their size, colours at the front and the rear, band and the pattern of their
/// registrations, for the map catalogue's countries (New York's and Colorado's, Quebec's, New South Wales' and Western
/// Cape's own plates) and a few more of Europe's. The registrations are drawn at random in the country's pattern. Drawn with a
/// 5 x 7 pixel font, as wide or narrow as the plate asks: at the size a plate has in a view, a few pixels a character.
/// </summary>
public sealed class NumberPlateStyle
{
    public enum Band { None, Eu, Top }

    /// <summary>The plate's size in metres.</summary>
    public float Width = 0.52f, Height = 0.11f;
    /// <summary>The registration: 9 a digit, X a letter of <see cref="Letters"/>; anything else as it stands. Several: one at random.</summary>
    public string[] Patterns = { "XX-999-X" };
    public string Letters = "ABCDEFGHJKLMNPRSTUVWXYZ";
    public Color32 Rear = White, Front = White, Ink = Black, BandColour = EuBlue;
    /// <summary>The plate has a rim in the ink's colour.</summary>
    public bool Rim = true;
    public Band Banded = Band.None;
    /// <summary>The band's text (a country code, a state's or country's name), or without a band the small line over the registration.</summary>
    public string Text = "";
    /// <summary>The registration's first characters on a line of their own over the rest (Japan's office and class): how many.</summary>
    public int UpperLine;
    /// <summary>No plate at the front (Quebec).</summary>
    public bool RearOnly;

    static Color32 White => new Color32(238, 238, 234, 255);
    static Color32 Black => new Color32(20, 20, 20, 255);
    static Color32 EuBlue => new Color32(0, 51, 153, 255);
    static Color32 Yellow => new Color32(247, 196, 0, 255);

    // (letters of the 5 x 7 font only: Egypt's and Laos' few, simple ones of their own scripts; see Glyphs)
    static readonly Dictionary<string, NumberPlateStyle> Styles = new Dictionary<string, NumberPlateStyle>
    {
        // sidecodes 7 (99-XXX-9), 8 (9-XXX-99) and 9 (XX-999-X); no vowels, nor C, M, Q, W, Y
        ["Netherlands"] = new NumberPlateStyle { Patterns = new[] { "99-XXX-9", "9-XXX-99", "XX-999-X" }, Letters = "BDFGHJKLNPRSTVXZ", Rear = Yellow, Front = Yellow, Banded = Band.Eu, Text = "NL" },
        ["Belgium"] = new NumberPlateStyle { Patterns = new[] { "1-XXX-999", "2-XXX-999" }, Ink = new Color32(150, 30, 35, 255), Banded = Band.Eu, Text = "B" },
        ["Spain"] = new NumberPlateStyle { Patterns = new[] { "9999 XXX" }, Letters = "BCDFGHJKLMNPRSTVWXYZ", Banded = Band.Eu, Text = "E" },
        ["Germany"] = new NumberPlateStyle { Patterns = new[] { "B XX 9999", "M XX 999", "K XX 9999" }, Banded = Band.Eu, Text = "D" },
        ["France"] = new NumberPlateStyle { Patterns = new[] { "XX-999-XX" }, Banded = Band.Eu, Text = "F" },
        ["Italy"] = new NumberPlateStyle { Patterns = new[] { "XX 999XX" }, Banded = Band.Eu, Text = "I" },
        ["Austria"] = new NumberPlateStyle { Patterns = new[] { "W 99999X" }, Banded = Band.Eu, Text = "A" },
        ["Poland"] = new NumberPlateStyle { Patterns = new[] { "WX 9999X" }, Banded = Band.Eu, Text = "PL" },
        // (a yellow plate behind, a white one in front; no rim)
        ["United Kingdom"] = new NumberPlateStyle { Patterns = new[] { "LX99 XXX", "GX99 XXX" }, Rear = Yellow, Rim = false },
        ["Kenya"] = new NumberPlateStyle { Patterns = new[] { "KDX 999X", "KCX 999X" }, Rear = Yellow },
        ["South Africa"] = new NumberPlateStyle { Patterns = new[] { "CL 99999" }, Ink = new Color32(20, 50, 130, 255) },   // (CL: Stellenbosch)
        ["Egypt"] = new NumberPlateStyle { Width = 0.35f, Height = 0.17f, Patterns = new[] { "9999 XXX" }, Letters = "\u0627\u0631\u0648\u062F", Banded = Band.Top, BandColour = new Color32(40, 130, 200, 255), Text = "EGYPT" },
        // (the land transport office and the class over the serial number, in green: "Shinagawa 330")
        ["Japan"] = new NumberPlateStyle { Width = 0.33f, Height = 0.165f, Patterns = new[] { "\u54C1\u5DDD 339\u304F 99-99", "\u54C1\u5DDD 509\u3057 99-99" }, UpperLine = 6, Ink = new Color32(15, 90, 55, 255) },
        ["Vietnam"] = new NumberPlateStyle { Patterns = new[] { "51X-999.99" }, Letters = "ABCDEFGHK" },
        ["Laos"] = new NumberPlateStyle { Width = 0.36f, Height = 0.12f, Patterns = new[] { "XX 9999" }, Letters = "\u0E81\u0E9A", Rear = Yellow, Front = Yellow },
        ["New York"] = new NumberPlateStyle { Width = 0.305f, Height = 0.152f, Patterns = new[] { "XXX-9999" }, Ink = new Color32(20, 35, 90, 255), Text = "NEW YORK", Rim = false },
        ["United States"] = new NumberPlateStyle { Width = 0.305f, Height = 0.152f, Patterns = new[] { "XXX-9999", "9XXX999" }, Ink = new Color32(20, 35, 90, 255), Rim = false },
        // (Colorado: white on green)
        ["Boulder"] = new NumberPlateStyle { Width = 0.305f, Height = 0.152f, Patterns = new[] { "XXX-X99" }, Rear = new Color32(20, 85, 55, 255), Front = new Color32(20, 85, 55, 255), Ink = White, Text = "COLORADO", Rim = false },
        ["Canada"] = new NumberPlateStyle { Width = 0.305f, Height = 0.152f, Patterns = new[] { "XXXX 999" }, Ink = new Color32(20, 60, 150, 255), Rim = false },
        ["Montreal"] = new NumberPlateStyle { Width = 0.305f, Height = 0.152f, Patterns = new[] { "X99 XXX" }, Ink = new Color32(20, 60, 150, 255), Text = "QUEBEC", Rim = false, RearOnly = true },
        ["Brazil"] = new NumberPlateStyle { Width = 0.40f, Height = 0.13f, Patterns = new[] { "XXX9X99" }, Banded = Band.Top, Text = "BRASIL" },
        ["Uruguay"] = new NumberPlateStyle { Width = 0.40f, Height = 0.13f, Patterns = new[] { "SXX 9999" }, Banded = Band.Top, Text = "URUGUAY" },
        ["Peru"] = new NumberPlateStyle { Width = 0.36f, Height = 0.12f, Patterns = new[] { "X9X-999" }, Text = "PERU" },
        ["Australia"] = new NumberPlateStyle { Width = 0.372f, Height = 0.134f, Patterns = new[] { "XXX-999" } },
        ["Sydney"] = new NumberPlateStyle { Width = 0.372f, Height = 0.107f, Patterns = new[] { "XXX-99X" }, Rear = Yellow, Front = Yellow, Text = "NEW SOUTH WALES" },
        ["New Zealand"] = new NumberPlateStyle { Width = 0.36f, Height = 0.125f, Patterns = new[] { "XXX999" }, Rim = false },
    };

    /// <summary>The style's name for a map's country and city, or null where there are no plates for it.</summary>
    public static string For(string country, string city) => city != null && Styles.ContainsKey(city) ? city : country != null && Styles.ContainsKey(country) ? country : null;
    public static NumberPlateStyle Of(string name) => Styles[name];
    public static IEnumerable<string> Names => Styles.Keys;

    /// <summary>A registration in this style's pattern.</summary>
    public string Registration(System.Random rng)
    {
        var pattern = Patterns[rng.Next(Patterns.Length)];
        // (the pattern's own letters stand: X only where it is a letter to draw, 9 a digit)
        return new string(pattern.Select(c => c == 'X' ? Letters[rng.Next(Letters.Length)] : c == '9' ? (char)('0' + rng.Next(10)) : c).ToArray());
    }

    /// <summary>The plate's face, its rows from the bottom up, as a texture takes them.</summary>
    public Color32[] Face(string text, bool rear, out int w, out int h)
    {
        // (400 px a metre; a small plate's characters are narrow, 600)
        float ppm = Width < 0.45f ? 600f : 400f;
        int W = Mathf.RoundToInt(Width * ppm), H = Mathf.RoundToInt(Height * ppm);
        w = W; h = H;
        var px = new Color32[W * H];
        var ground = rear ? Rear : Front;
        for (int i = 0; i < px.Length; i++) px[i] = ground;
        void Set(int x, int y, Color32 c) { if (x >= 0 && x < W && y >= 0 && y < H) px[(H - 1 - y) * W + x] = c; }
        void Fill(int x0, int y0, int x1, int y1, Color32 c) { for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) Set(x, y, c); }
        void Line(string s, int x0, int y0, int sx, int sy, int gap, Color32 c)
        {
            foreach (char ch in s)
            {
                if (Glyphs.TryGetValue(ch, out var rows))
                    for (int r = 0; r < 7; r++) for (int col = 0; col < 5; col++)
                        if ((rows[r] >> (4 - col) & 1) != 0) Fill(x0 + col * sx, y0 + r * sy, x0 + (col + 1) * sx, y0 + (r + 1) * sy, c);
                x0 += 5 * sx + gap;
            }
        }
        // (a line of text as large as its box takes, its characters no wider than high, in the box's middle)
        void Centred(string s, int x0, int y0, int x1, int y1, Color32 c)
        {
            if (s.Length == 0) return;
            int sy = Mathf.Max(1, (y1 - y0) / 7);
            int sx = Mathf.Clamp(Mathf.FloorToInt((x1 - x0) / (s.Length * 5.75f - 0.75f)), 1, sy);
            int gap = Mathf.Max(1, Mathf.RoundToInt(0.75f * sx));
            int wide = s.Length * (5 * sx + gap) - gap;
            Line(s, x0 + (x1 - x0 - wide) / 2, y0 + (y1 - y0 - 7 * sy) / 2, sx, sy, gap, c);
        }
        if (Rim) { Fill(0, 0, W, 2, Ink); Fill(0, H - 2, W, H, Ink); Fill(0, 0, 2, H, Ink); Fill(W - 2, 0, W, H, Ink); }
        int left = 4, top = 4;
        if (Banded == Band.Eu)
        {
            Fill(2, 2, 22, H - 2, BandColour);
            int wide = Text.Length * 6 - 1;
            Line(Text, 12 - wide / 2, H - 18, 1, 1, 1, White);
            left = 24;
        }
        else if (Banded == Band.Top)
        {
            int band = Mathf.RoundToInt(H * 0.24f);
            Fill(0, 0, W, band, BandColour);
            Centred(Text, W / 4, 3, W * 3 / 4, band - 2, White);
            top = band + 2;
        }
        else if (Text.Length > 0)
        {
            int line = Mathf.RoundToInt(H * 0.2f);
            Centred(Text, W / 8, 4, W * 7 / 8, 4 + line, Ink);
            top = 4 + line;
        }
        int margin = Mathf.RoundToInt((H - top) * 0.13f);
        if (UpperLine > 0)
        {
            int half = top + Mathf.RoundToInt((H - top) * 0.34f);
            Centred(text.Substring(0, UpperLine), W / 5, top + 2, W * 4 / 5, half, Ink);
            Centred(text.Substring(UpperLine), left, half + margin / 2, W - 4, H - margin, Ink);
        }
        else Centred(text, left, top + margin, W - 4, H - margin - 2, Ink);
        return px;
    }

    // a 5 x 7 pixel font for the plates' characters (rows top to bottom, 5 bits each)
    static readonly Dictionary<char, int[]> Glyphs = new Dictionary<char, int[]>
    {
        ['0'] = new[] { 14, 17, 19, 21, 25, 17, 14 }, ['1'] = new[] { 4, 12, 4, 4, 4, 4, 14 }, ['2'] = new[] { 14, 17, 1, 2, 4, 8, 31 },
        ['3'] = new[] { 31, 2, 4, 2, 1, 17, 14 }, ['4'] = new[] { 2, 6, 10, 18, 31, 2, 2 }, ['5'] = new[] { 31, 16, 30, 1, 1, 17, 14 },
        ['6'] = new[] { 6, 8, 16, 30, 17, 17, 14 }, ['7'] = new[] { 31, 1, 2, 4, 8, 8, 8 }, ['8'] = new[] { 14, 17, 17, 14, 17, 17, 14 },
        ['9'] = new[] { 14, 17, 17, 15, 1, 2, 12 }, ['A'] = new[] { 14, 17, 17, 31, 17, 17, 17 }, ['B'] = new[] { 30, 17, 17, 30, 17, 17, 30 },
        ['C'] = new[] { 14, 17, 16, 16, 16, 17, 14 }, ['D'] = new[] { 28, 18, 17, 17, 17, 18, 28 }, ['E'] = new[] { 31, 16, 16, 30, 16, 16, 31 },
        ['F'] = new[] { 31, 16, 16, 30, 16, 16, 16 }, ['G'] = new[] { 14, 17, 16, 23, 17, 17, 15 }, ['H'] = new[] { 17, 17, 17, 31, 17, 17, 17 },
        ['I'] = new[] { 14, 4, 4, 4, 4, 4, 14 }, ['J'] = new[] { 7, 2, 2, 2, 2, 18, 12 }, ['K'] = new[] { 17, 18, 20, 24, 20, 18, 17 },
        ['L'] = new[] { 16, 16, 16, 16, 16, 16, 31 }, ['M'] = new[] { 17, 27, 21, 21, 17, 17, 17 }, ['N'] = new[] { 17, 17, 25, 21, 19, 17, 17 },
        ['O'] = new[] { 14, 17, 17, 17, 17, 17, 14 }, ['P'] = new[] { 30, 17, 17, 30, 16, 16, 16 }, ['Q'] = new[] { 14, 17, 17, 17, 21, 18, 13 },
        ['R'] = new[] { 30, 17, 17, 30, 20, 18, 17 }, ['S'] = new[] { 15, 16, 16, 14, 1, 1, 30 }, ['T'] = new[] { 31, 4, 4, 4, 4, 4, 4 },
        ['U'] = new[] { 17, 17, 17, 17, 17, 17, 14 }, ['V'] = new[] { 17, 17, 17, 17, 17, 10, 4 }, ['W'] = new[] { 17, 17, 17, 21, 21, 27, 17 },
        ['X'] = new[] { 17, 17, 10, 4, 10, 17, 17 }, ['Y'] = new[] { 17, 17, 10, 4, 4, 4, 4 }, ['Z'] = new[] { 31, 1, 2, 4, 8, 16, 31 },
        ['-'] = new[] { 0, 0, 0, 14, 0, 0, 0 }, ['.'] = new[] { 0, 0, 0, 0, 0, 4, 0 },
        // Arabic alef, reh, waw, dal; Lao ko and bo; the kanji of Shinagawa and two hiragana
        ['\u0627'] = new[] { 4, 4, 4, 4, 4, 4, 4 }, ['\u0631'] = new[] { 0, 0, 1, 1, 1, 2, 28 }, ['\u0648'] = new[] { 0, 6, 9, 7, 1, 2, 28 }, ['\u062F'] = new[] { 0, 4, 2, 1, 1, 30, 0 },
        ['\u0E81'] = new[] { 14, 17, 1, 13, 17, 17, 17 }, ['\u0E9A'] = new[] { 17, 17, 17, 17, 17, 17, 31 },
        ['\u54C1'] = new[] { 14, 10, 14, 0, 27, 27, 27 }, ['\u5DDD'] = new[] { 21, 21, 21, 21, 21, 17, 17 }, ['\u304F'] = new[] { 2, 4, 8, 16, 8, 4, 2 }, ['\u3057'] = new[] { 8, 8, 8, 8, 8, 9, 6 },
    };
    /// <summary>Whether the font draws that character.</summary>
    public static bool Draws(char c) => c == ' ' || Glyphs.ContainsKey(c);
}
