using System.Text.RegularExpressions;

namespace HaNotes;

/// <summary>Einkaufsliste: Artikel-Schlüssel (ohne Mengenangabe), Ladenbereiche, Startwörterbuch.</summary>
public static partial class Shopping
{
    /// <summary>
    /// Startbereiche (Name, Symbol). Sie landen bei der Migration in shop_categories und sind danach frei bearbeitbar.
    /// Der Name dient zugleich als seed_key, über den das Startwörterbuch auch nach Umbenennen den Bereich findet.
    /// </summary>
    public static readonly (string Name, string Icon)[] DefaultCategories =
    [
        ("Obst & Gemüse", "🥦"), ("Brot & Backwaren", "🥖"), ("Kühlregal", "🧀"), ("Fleisch & Fisch", "🥩"), ("Tiefkühl", "🧊"),
        ("Vorrat", "🥫"), ("Getränke", "🧃"), ("Süßes & Snacks", "🍫"), ("Drogerie", "🧴"), ("Haushalt", "🧽"), ("Sonstiges", "📦"),
    ];

    [GeneratedRegex(@"^\s*\d+([.,]\d+)?\s*(x|×|stk\.?|stück|g|gr|kg|l|ml|pck\.?|packung(en)?|dosen?|flaschen?|becher|bund|gläser|glas|netz|tüten?)?\.?\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Quantity();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^\s*(\d{1,3})\s*(?:x|×|stk\.?|stück)?\s+(\S.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingCount();

    [GeneratedRegex(@"^(\S.*?)\s+(?:(\d{1,3})\s*[x×]|[x×]\s*(\d{1,3}))$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingCount();

    [GeneratedRegex(@"^(g|gr|kg|l|ml|cl)\b\.?", RegexOptions.IgnoreCase)]
    private static partial Regex Unit();

    public const int MaxQty = 999;

    /// <summary>
    /// „4x Butter“, „4 Butter“, „Butter x4“, „Butter 4x“ → (4, „Butter“, true). Mengen mit Einheit
    /// („500 g Hack“, „1,5 l Cola“) bleiben Text → (1, Text, false).
    /// </summary>
    public static (int Qty, string Text, bool Explicit) ParseQuantity(string input)
    {
        var s = input.Trim();
        var m = LeadingCount().Match(s);
        if (m.Success && !Unit().IsMatch(m.Groups[2].Value) && int.TryParse(m.Groups[1].Value, out var q) && q > 0)
            return (Math.Min(q, MaxQty), m.Groups[2].Value.Trim(), true);
        m = TrailingCount().Match(s);
        if (m.Success && int.TryParse(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value, out q) && q > 0)
            return (Math.Min(q, MaxQty), m.Groups[1].Value.Trim(), true);
        return (1, s, false);
    }

    /// <summary>„2x Milch“, „500 g Hack“ → „milch“, „hack“ (für Duplikate, Vorschläge, Kategorien).</summary>
    public static string Key(string text)
    {
        var t = Spaces().Replace(Quantity().Replace(text.Trim(), ""), " ").Trim().ToLowerInvariant();
        return t.Length == 0 ? text.Trim().ToLowerInvariant() : t;
    }

    /// <summary>Kategorie aus dem Startwörterbuch: exakt, dann einzelnes Wort, dann längstes Wortende (Vollmilch → milch).</summary>
    public static string? Guess(string key)
    {
        if (Seed.TryGetValue(key, out var c)) return c;
        foreach (var w in key.Split([' ', '-', ',', '/'], StringSplitOptions.RemoveEmptyEntries).Reverse())
            if (Seed.TryGetValue(w, out c)) return c;
        var best = Seed.Where(kv => kv.Key.Length >= 4 && key.EndsWith(kv.Key, StringComparison.Ordinal))
                       .OrderByDescending(kv => kv.Key.Length).FirstOrDefault();
        return best.Value;
    }

    private static readonly Dictionary<string, string> Seed = Build(new()
    {
        ["Obst & Gemüse"] = "obst gemüse apfel äpfel banane bananen birne birnen orange orangen mandarinen zitrone zitronen limette limetten trauben weintrauben erdbeeren beeren heidelbeeren himbeeren kiwi kiwis mango ananas melone avocado avocados tomate tomaten gurke gurken paprika zucchini karotte karotten möhre möhren kartoffel kartoffeln zwiebel zwiebeln knoblauch salat eisbergsalat rucola spinat brokkoli blumenkohl pilze champignons lauch porree ingwer petersilie basilikum schnittlauch kräuter radieschen sellerie kohlrabi aubergine kürbis",
        ["Brot & Backwaren"] = "brot brötchen semmel semmeln toast toastbrot baguette brezel brezeln laugenbrezel croissant croissants kuchen vollkornbrot fladenbrot wraps",
        ["Kühlregal"] = "milch butter käse joghurt quark sahne schmand frischkäse mozzarella feta eier margarine aufschnitt wurst salami schinken hafermilch pudding skyr kefir buttermilch",
        ["Fleisch & Fisch"] = "fleisch hackfleisch hack hähnchen hühnchen hähnchenbrust schnitzel steak würstchen bratwurst lachs fisch garnelen speck gulasch",
        ["Tiefkühl"] = "pizza tiefkühlpizza pommes eiswürfel fischstäbchen tiefkühlgemüse rahmspinat",
        ["Vorrat"] = "nudeln spaghetti penne reis mehl zucker salz pfeffer öl olivenöl essig ketchup senf mayonnaise mayo tomatenmark linsen bohnen mais thunfisch müsli haferflocken cornflakes honig marmelade nutella kaffee kaffeebohnen gewürze brühe soße sauce backpulver hefe konserven",
        ["Getränke"] = "wasser mineralwasser sprudel saft apfelsaft orangensaft cola limo limonade bier wein sekt eistee schorle apfelschorle",
        ["Süßes & Snacks"] = "schokolade chips kekse gummibärchen bonbons süßigkeiten nüsse erdnüsse popcorn kaugummi salzstangen",
        ["Drogerie"] = "zahnpasta zahnbürste shampoo duschgel seife deo toilettenpapier klopapier taschentücher windeln creme sonnencreme rasierer wattepads tampons binden spülung",
        ["Haushalt"] = "spülmittel waschmittel müllbeutel küchenrolle alufolie frischhaltefolie backpapier schwamm schwämme batterien glühbirne putzmittel weichspüler spültabs geschirrtabs",
    });

    private static Dictionary<string, string> Build(Dictionary<string, string> byCategory)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (cat, words) in byCategory)
            foreach (var w in words.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                d.TryAdd(w, cat);
        // „eis“ (zu kurz für Wortenden) nur exakt
        d.TryAdd("eis", "Tiefkühl");
        d.TryAdd("tee", "Vorrat");
        return d;
    }
}
