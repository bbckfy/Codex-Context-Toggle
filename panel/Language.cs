using System.Globalization;

namespace LocalContext
{
internal static class Language
{
    public static bool Chinese = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
    public static string Pick(string zh, string en)
    {
        return Chinese ? zh : en;
    }
}
}
