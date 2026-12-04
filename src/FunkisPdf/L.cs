using System.Globalization;

namespace FunkisPdf;

/// <summary>
/// UI texts. The English text in the code is the key; other languages are
/// dictionaries keyed by it (see L.Sv.cs). The language follows Windows'
/// display language. FUNKIS_LANG=sv|en (or any culture name) overrides it,
/// which also sets the number format.
/// </summary>
public static partial class L
{
    static readonly Dictionary<string, string>? Dict = Pick();

    static Dictionary<string, string>? Pick()
    {
        var forced = Environment.GetEnvironmentVariable("FUNKIS_LANG");
        if (!string.IsNullOrWhiteSpace(forced))
        {
            try
            {
                var c = CultureInfo.GetCultureInfo(forced.Trim() switch { "sv" => "sv-SE", "en" => "en-US", var x => x });
                CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = c;
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = c;
            }
            catch (CultureNotFoundException) { }
        }
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "sv" => Swedish(),
            _ => null,
        };
    }

    /// <summary>Touch at startup so the language (and a forced culture) is set before any UI is built.</summary>
    public static void Init() => _ = Dict;

    public static bool IsSwedish => Dict != null;

    /// <summary>Translate.</summary>
    public static string T(string en) => Dict != null && Dict.TryGetValue(en, out var s) ? s : en;

    /// <summary>Translate, then fill in {0}, {1}… with the current number format.</summary>
    public static string F(string en, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(en), args);
}
