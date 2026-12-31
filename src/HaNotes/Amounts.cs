using System.Globalization;
using System.Text.RegularExpressions;

namespace HaNotes;

/// <summary>Zerlegte Eingabe der Einkaufsliste: Stückzahl, Mengenangabe („400 g“, „2 Dosen“, „400 g + 1 Packung“), Artikel.</summary>
/// <param name="Explicit">Die Eingabe nennt eine Menge (sonst nur der Artikel).</param>
public readonly record struct ParsedItem(int Qty, string Amount, string Text, bool Explicit);

/// <summary>
/// Mengen der Einkaufsliste. Gespeichert werden die Stückzahl (Zahl, 1 = keine Angabe) und daneben Maße und Packungen als
/// lesbarer Text, dessen Teile mit „ + “ verbunden sind. Gleiche Einheiten werden addiert (400 g + 800 g = 1,2 kg).
/// </summary>
public static partial class Amounts
{
    private const string Metric = "kilogramm|kg|gramm|gr|g|milliliter|ml|zentiliter|cl|deziliter|dl|liter|l";
    private const decimal MaxValue = 99999;

    /// <summary>Packungen: Einzahl, Mehrzahl, weitere Schreibweisen.</summary>
    private static readonly (string One, string Many, string[] Also)[] Packs =
    [
        ("Packung", "Packungen", ["pck", "pkg", "pack", "packs"]), ("Päckchen", "Päckchen", []), ("Dose", "Dosen", []),
        ("Flasche", "Flaschen", []), ("Becher", "Becher", []), ("Bund", "Bund", ["bünde"]), ("Glas", "Gläser", []),
        ("Netz", "Netze", []), ("Tüte", "Tüten", []), ("Beutel", "Beutel", []), ("Kiste", "Kisten", []), ("Kasten", "Kästen", []),
        ("Kopf", "Köpfe", []), ("Stange", "Stangen", []), ("Rolle", "Rollen", []), ("Tafel", "Tafeln", []), ("Tube", "Tuben", []),
        ("Pfund", "Pfund", []), ("Scheibe", "Scheiben", []), ("Blatt", "Blatt", ["blätter"]), ("Würfel", "Würfel", []),
        ("Knolle", "Knollen", []), ("Karton", "Kartons", []), ("Sack", "Säcke", []), ("Portion", "Portionen", []),
    ];

    private static readonly Dictionary<string, (string One, string Many)> PackByName = Packs
        .SelectMany(p => new[] { p.One, p.Many }.Concat(p.Also).Select(n => (Name: n.ToLowerInvariant(), Pack: (p.One, p.Many))))
        .GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().Pack);

    // Längere Namen zuerst, sonst gewinnt „pack“ vor „packung“
    private static readonly string PackNames = string.Join('|', PackByName.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape));

    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string N = "(?<n>" + Shopping.Number + ")";
    private static readonly Regex Paren = new(@"^(?<t>\S.*?)\s+\((?<a>\d[^()]*)\)$", Opt);
    private static readonly Regex Multi = new(@"^(?<c>\d{1,3})\s*[x×]\s*" + N + @"\s*(?<u>" + Metric + @")\.?\s+(?<t>\S.*)$", Opt);
    private static readonly Regex Kitchen = new("^" + N + @"\s*(?:" + Shopping.Kitchen + @")\.?\s+(?<t>\S.*)$", Opt);
    private static readonly Regex Measured = new("^" + N + @"\s*(?:(?<u>" + Metric + @")|(?:[x×]\s*)?(?<u>" + PackNames + @"))\.?\s+(?<t>\S.*)$", Opt);
    private static readonly Regex Counted = new(@"^(?<c>\d{1,3})\s*(?:x|×|stk\.?|stück)?\s+(?<t>\S.*)$", Opt);
    private static readonly Regex CountedEnd = new(@"^(?<t>\S.*?)\s+(?:(?<c>\d{1,3})\s*[x×]|[x×]\s*(?<c>\d{1,3}))$", Opt);
    private static readonly Regex MeasuredEnd = new(@"^(?<t>\S.*?)\s+" + N + @"\s*(?<u>" + Metric + @")\.?$", Opt);
    // „500 g“ ohne Artikel, „1 ½ Zwiebeln“, „1 1/2 Zwiebeln“: die Zahl davor ist keine Stückzahl
    private static readonly Regex NoCount = new(@"^(?:(?:" + Metric + @")\.?$|[½⅓⅔¼¾⅛⅜⅝⅞]|\d+/\d)", Opt);
    private static readonly Regex MultiPart = new(@"^(?<c>\d{1,3})\s*[x×]\s*" + N + @"\s*(?<u>" + Metric + @")\.?$", Opt);
    private static readonly Regex Part = new("^" + N + @"\s*(?<u>[^\W\d]+)?\.?$", Opt);
    private static readonly Regex KitchenUnit = new("^(?:" + Shopping.Kitchen + ")$", Opt);

    private readonly record struct Piece(decimal Value, string Unit)
    {
        public bool Mass => Unit is "g" or "kg";
        public bool Volume => Unit is "ml" or "l";
        public decimal Base => Unit is "kg" or "l" ? Value * 1000 : Value;

        public bool Fits(Piece o) => (Mass && o.Mass) || (Volume && o.Volume) || string.Equals(Unit, o.Unit, StringComparison.OrdinalIgnoreCase);

        public Piece Plus(Piece o)
        {
            if (!Mass && !Volume) return this with { Value = Math.Min(MaxValue, Value + o.Value) };
            var sum = Math.Min(MaxValue * 1000, Base + o.Base);
            return sum >= 1000 ? new(sum / 1000, Mass ? "kg" : "l") : new(sum, Mass ? "g" : "ml");
        }

        public override string ToString()
        {
            var v = Show(Value);
            if (Unit.Length == 0) return v;
            if (Unit.StartsWith('×')) return $"{v} {Unit}"; // „6 × 1,5 l“
            return PackByName.TryGetValue(Unit.ToLowerInvariant(), out var p) ? $"{v} {(Value > 1 ? p.Many : p.One)}" : $"{v} {Unit}";
        }
    }

    private static string Show(decimal v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture).Replace('.', ',');

    /// <summary>„1,5“, „1/2“, „1 1/2“, „1 ½“; bei „10–15“ die größere Zahl (lieber genug einkaufen).</summary>
    private static decimal Value(string s)
    {
        s = s.Trim();
        if (s.Split(['-', '–'], 2) is { Length: 2 } range) s = range[1].Trim();
        const string glyphs = "½⅓⅔¼¾⅛⅜⅝⅞";
        decimal[] values = [0.5m, 1m / 3, 2m / 3, 0.25m, 0.75m, 0.125m, 0.375m, 0.625m, 0.875m];
        if (s.Length > 0 && glyphs.IndexOf(s[^1]) is >= 0 and var g)
            return values[g] + (s.Length > 1 ? Value(s[..^1]) : 0);
        if (s.IndexOf('/') is > 0 and var slash)
        {
            var left = s[..slash].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var bottom = Plain(s[(slash + 1)..]);
            return bottom == 0 ? 0 : (left.Length > 1 ? Plain(left[0]) : 0) + Plain(left[^1]) / bottom;
        }
        return Plain(s);
    }

    private static decimal Plain(string s) =>
        decimal.TryParse(s.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static Piece Make(string number, string unit)
    {
        var v = Value(number);
        return unit.ToLowerInvariant() switch
        {
            "" or "stk" or "stück" => new(v, ""),
            "g" or "gr" or "gramm" => new(v, "g"),
            "kg" or "kilogramm" => new(v, "kg"),
            "ml" or "milliliter" => new(v, "ml"),
            "l" or "liter" => new(v, "l"),
            "cl" or "zentiliter" => new(v * 10, "ml"),
            "dl" or "deziliter" => new(v * 100, "ml"),
            var u => new(v, PackByName.TryGetValue(u, out var p) ? p.One : unit),
        };
    }

    private static Piece? ParsePiece(string s)
    {
        s = s.Trim();
        if (MultiPart.Match(s) is { Success: true } m)
            return Valid(new(Plain(m.Groups["c"].Value), "× " + Make(m.Groups["n"].Value, m.Groups["u"].Value)));
        return Part.Match(s) is { Success: true } p ? Valid(Make(p.Groups["n"].Value, p.Groups["u"].Value)) : null;
    }

    private static Piece? Valid(Piece p) => p.Value is > 0 and <= MaxValue ? p : null;

    private static List<Piece>? ParsePieces(string s)
    {
        var list = new List<Piece>();
        foreach (var part in s.Split('+'))
        {
            if (ParsePiece(part) is not { } piece) return null;
            Add(list, piece);
        }
        return list;
    }

    private static void Add(List<Piece> list, Piece p)
    {
        var at = list.FindIndex(x => x.Fits(p));
        if (at < 0) list.Add(p); else list[at] = list[at].Plus(p);
    }

    /// <summary>Teile → Stückzahl (Teile ohne Einheit, aufgerundet) und Rest als Text.</summary>
    private static (int Qty, string Amount) Store(List<Piece> pieces)
    {
        var count = pieces.Where(p => p.Unit.Length == 0).Sum(p => p.Value);
        return ((int)Math.Clamp(Math.Ceiling(count), 1, Shopping.MaxQty), string.Join(" + ", pieces.Where(p => p.Unit.Length > 0)));
    }

    /// <summary>Eingabe im Mengenfeld: „3“, „400 g“, „2 Dosen“, „400 g + 1 Packung“; leer = keine Menge. null = nicht verstanden.</summary>
    public static (int Qty, string Amount)? Read(string input) =>
        string.IsNullOrWhiteSpace(input) ? (1, "") : ParsePieces(input) is { } p ? Store(p) : null;

    /// <summary>Eingabezeile der Einkaufsliste zerlegen. Küchenmaße (EL, TL, Prise …) fallen weg: zum Einkaufen zählt nur der Artikel.</summary>
    public static ParsedItem Parse(string input)
    {
        var s = input.Trim();
        // „Mehl (400 g + 1 Packung)“ – so gibt HaNotes gemischte Mengen selbst aus. „Windeln (4)“ bleibt Text.
        if (Paren.Match(s) is { Success: true } b && ParsePieces(b.Groups["a"].Value) is { } inner && inner.Any(p => p.Unit.Length > 0))
        {
            var (q, a) = Store(inner);
            return Item(q, a, b.Groups["t"].Value);
        }
        if (Multi.Match(s) is { Success: true } x && Times(x.Groups["c"].Value, x) is { } times)
            return Item(1, times, x.Groups["t"].Value);
        if (Kitchen.Match(s) is { Success: true } k)
            return Item(1, "", k.Groups["t"].Value) with { Explicit = false };
        if (Measured.Match(s) is { Success: true } m && Valid(Make(m.Groups["n"].Value, m.Groups["u"].Value)) is { } piece)
            return Item(1, piece.ToString(), m.Groups["t"].Value);
        var c = Counted.Match(s);
        if (!c.Success || NoCount.IsMatch(c.Groups["t"].Value)) c = CountedEnd.Match(s);
        if (c.Success && int.Parse(c.Groups["c"].Value, CultureInfo.InvariantCulture) is > 0 and var count)
        {
            var rest = c.Groups["t"].Value;
            // „2 Cola 1,5 l“ = zwei Flaschen, nicht 3 l
            if (count > 1 && MeasuredEnd.Match(rest) is { Success: true } r && Times(c.Groups["c"].Value, r) is { } each)
                return Item(1, each, r.Groups["t"].Value);
            return Item(count, "", rest);
        }
        if (MeasuredEnd.Match(s) is { Success: true } e && Valid(Make(e.Groups["n"].Value, e.Groups["u"].Value)) is { } end)
            return Item(1, end.ToString(), e.Groups["t"].Value);
        return Item(1, "", s) with { Explicit = false };
    }

    private static string? Times(string count, Match m) =>
        ParsePiece($"{count} × {m.Groups["n"].Value} {m.Groups["u"].Value}") is { } p ? (p.Value > 1 ? p.ToString() : p.Unit[2..]) : null;

    // Rezepte nennen die Einzahl („Ei“); auf der Liste soll es derselbe Artikel wie „Eier“ sein
    private static ParsedItem Item(int qty, string amount, string text)
    {
        text = text.Trim();
        return new(qty, amount, text.Equals("Ei", StringComparison.OrdinalIgnoreCase) ? "Eier" : text, true);
    }

    /// <summary>Neue Menge zu einer vorhandenen addieren. „Mehl“ ohne Menge + „400 g“ = „400 g“.</summary>
    public static (int Qty, string Amount) Sum(int qty, string amount, ParsedItem add)
    {
        if (amount.Length == 0 && add.Amount.Length == 0) return (Math.Min(Shopping.MaxQty, qty + add.Qty), "");
        var pieces = new List<Piece>();
        void Take(int q, string a)
        {
            foreach (var p in a.Length == 0 ? [] : ParsePieces(a) ?? []) Add(pieces, p);
            if (q > 1) Add(pieces, new(q, ""));
        }
        Take(qty, amount);
        Take(add.Qty, add.Amount);
        return Store(pieces);
    }

    /// <summary>Anzeige neben dem Artikel: „“, „3“, „400 g“, „400 g + 3“.</summary>
    public static string Label(int qty, string amount) =>
        amount.Length == 0 ? (qty > 1 ? qty.ToString(CultureInfo.InvariantCulture) : "") : qty > 1 ? $"{amount} + {qty}" : amount;

    /// <summary>Artikel mit Menge in einem Text (Home Assistant, Assist, OpenTodo, Umwandeln) – <see cref="Parse"/> liest ihn wieder genauso ein.</summary>
    public static string Compose(int qty, string amount, string text)
    {
        if (amount.Length == 0) return qty > 1 ? $"{qty}× {text}" : text;
        var front = $"{amount} {text}";
        return qty <= 1 && Parse(front) == new ParsedItem(1, amount, text, true) ? front : $"{text} ({Label(qty, amount)})";
    }

    /// <summary>
    /// Beschreibung eines Eintrags aus Home Assistant einarbeiten. Rezept-Apps schicken „Mehl“ mit „400 g, gesiebt“:
    /// die Mengen am Anfang werden übernommen, der Hinweis fürs Kochen entfällt. Jede andere Beschreibung wird angehängt.
    /// </summary>
    public static string WithDescription(string text, string? description)
    {
        var d = Regex.Replace(description ?? "", @"\s+", " ").Trim();
        if (d.Length == 0) return text;
        // Komma mit Leerzeichen trennt die Teile, „1,5 l“ bleibt ganz
        var parts = d.Split(", ").TakeWhile(p => ParsePiece(p) is not null).ToList();
        if (parts.Count == 0) return $"{text}, {d}";
        var pieces = new List<Piece>();
        foreach (var p in parts.Select(p => ParsePiece(p)!.Value).Where(p => !KitchenUnit.IsMatch(p.Unit))) Add(pieces, p);
        var (qty, amount) = Store(pieces);
        return Compose(qty, amount, text);
    }
}
