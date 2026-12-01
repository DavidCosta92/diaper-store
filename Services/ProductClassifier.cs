using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace panialera.Services;

// What can be read from a product's name and description without anyone typing it in.
// Type: broad group ("Pañal bebé", "Toallitas húmedas"...). Family: the product without size
// or pack ("HUGGIES FLEX COMFORT"), so every size, and a product deleted and created again,
// add up together. Size: only for diapers (and "TALLE n" in clothes). PackUnits: the "x 52".
public sealed record ProductTraits(string Type, string Family, string? Size, int? PackUnits)
{
    public bool IsBabyDiaper => Type == ProductClassifier.BabyDiaper;
}

// Reads the type, family, size and pack of a product from its free text. The size vocabulary
// came from the shop's own catalog: the tokens written in "size position" (before "x 52",
// after "TALLE") were counted and the ones with the shape of a size were kept.
public static class ProductClassifier
{
    public const string BabyDiaper = "Pañal bebé";
    public const string AdultDiaper = "Pañal adulto";
    public const string Other = "Otro";

    // Baby sizes from small to big. EG ("extra grande") is how adult sizes are often written.
    public static readonly IReadOnlyList<string> BabySizeOrder = ["RN", "P", "M", "G", "XG", "XXG", "XXXG", "J"];

    // Stage of the baby by the diaper size, to tell how long a customer may keep buying.
    // Approximate ages; they vary by brand and baby.
    public static string? BabyStage(string? size) => size switch
    {
        "RN" or "P" or "M" => "Bebé chico (0 a 8 meses)",
        "G" or "XG" => "Bebé mediano (8 meses a 2 años)",
        "XXG" or "XXXG" or "J" => "Bebé grande (2 años o más, cerca de dejar el pañal)",
        _ => null
    };

    // First match wins, so the specific groups go before the generic ones.
    private static readonly (string Type, Regex Pattern)[] Types =
    [
        ("Pañal de pileta", Rx(@"SPLASHERS|PILETA|DE AGUA")),
        ("Toallitas húmedas", Rx(@"TOALLAS? HUMEDA")),
        ("Higiene femenina", Rx(@"TOALLA FEMENINA|PROTECTOR DIARIO|NOSOTRAS|KOTEX|CALIPSO")),
        ("Maternidad", Rx(@"POST PARTO|PROTECTOR MAMARIO|SACALECHES|RACIONADOR")),
        ("Higiene y cuidado", Rx(@"JABON|SHAMPOO|OLEO|ALGODON|HISOPOS|ALCOHOL|TALCO|CURITAS|PRACTIBANO|PANUELOS|WOOLITE|BALSAMO|\bLUX\b|GUANTES|CEPILLO DE DIENTES|\bUNAS\b|ALICATE|COLONIA")),
        (AdultDiaper, Rx(@"ADULTO|PLENITUD|INCONTINENCIA|ROPA INTERIOR DESCARTABLE|ZALEAS|COMODIN (ANATOMICO|BASICO)")),
        (BabyDiaper, Rx(@"PANAL|HUGG|BABYSEC|DUFFY|PAMPERS|ESTRELLA PREMIUN|ESTRELLA PREMIUM")),
        ("Ropa", Rx(@"BODY|BIKER|REMERA|SHORT|PIJAMA|CAMPERA|CONJUNTO|MEDIAS?\b|\bROPA\b|MANTA")),
        ("Accesorios bebé", Rx(@"MAMADERA|CHUPETE|MORDILLO|VASO|PLATO|PELELA|REDUCTOR|ESPONJA|BANERA|ALFOMBRA|CEPILLO|PEINE|COLITAS|COLERO|TRABITAS|MOCHILA")),
        ("Juguetes", Rx(@"TINY|PELOTA|ROMPECABEZAS|TELEFONO|BURBUJERO|MUNECA|STI?C?KER|PULSERAS|UPA LALA|JUGUETE")),
        ("Alimentos", Rx(@"\bLECHE\b")),
    ];

    // Sizes as they are written: XXXG before XG before G, ranges like "P/M" or "G-XG".
    private const string SizeToken = @"XXXG|XXG|XG|EG|RN|JUNIOR|[PMG]/[PMG]|[PMGX]+-[PMGX]+|J|P|M|G";
    private static readonly Regex DiaperSize = Rx(@"(?:^|\s)(" + SizeToken + @")(?=\s*(?:X|POR)?\s*\d|\s|$)");
    private static readonly Regex TalleSize = Rx(@"TALLES?\s+([0-9][0-9\-]*|[A-Z/]{1,4})\b");
    // "x 52", "X 10 UN", "por 16"; not "x 500GR" or "X 200 ML", which are contents, not units.
    private static readonly Regex Pack = Rx(@"(?:\bX|\bPOR)\s*(\d+)(?!\d)(?!\s*(?:ML|GR|CC|LTS?)\b)(?=\s*(?:U\b|UN\b|UN\.|UNID|PAQ)|\s|$)");
    private static readonly Regex Colour = Rx(@"\((VERDE|AZUL)\)");
    private static readonly Regex SizeAndPackTail = Rx(@"(?:^|\s)(?:" + SizeToken + @")\s*(?:X|POR)\s*\d+.*$");
    private static readonly Regex PackTail = Rx(@"\bX\s*\d+.*$");
    private static readonly Regex Spaces = Rx(@"\s+");

    public static ProductTraits Classify(string? name, string? description, string? category = null)
    {
        var text = Normalize($"{name} {description} {category}").Replace("EXTRA GRANDE", "EG");
        var type = Types.FirstOrDefault(t => t.Pattern.IsMatch(text)).Type ?? Other;

        string? size = null;
        if (type.StartsWith("Pañal", StringComparison.Ordinal) && DiaperSize.Match(text) is { Success: true } d)
            size = d.Groups[1].Value;
        else if (TalleSize.Match(text) is { Success: true } t)
            size = t.Groups[1].Value;
        if (size == "JUNIOR")
            size = "J";

        int? units = Pack.Match(text) is { Success: true } p && int.TryParse(p.Groups[1].Value, out var u) ? u : null;

        return new ProductTraits(type, Family(name), size, units);
    }

    // The name without size, pack or colour hint; "HUGG" is short for HUGGIES.
    public static string Family(string? name)
    {
        var family = Normalize(name);
        family = Colour.Replace(family, " ");
        family = SizeAndPackTail.Replace(family, "");
        family = PackTail.Replace(family, "");
        if (family.StartsWith("HUGG ", StringComparison.Ordinal))
            family = "HUGGIES " + family[5..];
        family = Spaces.Replace(family, " ").Trim(' ', '-');
        return family.Length == 0 ? "(sin nombre)" : family;
    }

    // Upper case, no accents (Ñ becomes N) and single spaces, so "Pañal" and "PANAL" match.
    public static string Normalize(string? s)
    {
        var decomposed = (s ?? "").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        return Spaces.Replace(sb.ToString().ToUpperInvariant(), " ").Trim();
    }

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
}
