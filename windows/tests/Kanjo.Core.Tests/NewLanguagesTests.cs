using System.Globalization;
using Kanjo.App.Views;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>ja / de / es / hi：token 单位与 Swift Fmt 对齐、日期/星期/相对时间跟随 App 内语言、本地化文案可解析。</summary>
public sealed class NewLanguagesTests : KanjoTestCase
{
    private static readonly DateTimeOffset FixedReset = new(2026, 10, 31, 10, 40, 0, TimeSpan.Zero); // Saturday
    private static readonly DateTimeOffset FixedNow = new(2026, 10, 30, 10, 40, 0, TimeSpan.Zero);

    // MARK: - Tokens (parity with ui/Sources/KanjoCore/Formatting.swift)

    // ICU versions disagree on whether Spanish and French month/weekday abbreviations end in a dot
    // ("sáb." vs "sáb"), so compare those strings without dots.
    private static void AssertEqualIgnoringAbbreviationDots(string expected, string actual) =>
        Assert.Equal(expected.Replace(".", ""), actual.Replace(".", ""));

    [Fact]
    public void TestTokensJapaneseMatchesSwift()
    {
        Assert.Equal("9999", Fmt.Tokens(9999, "ja"));
        Assert.Equal("1.2万", Fmt.Tokens(12_345, "ja"));
        Assert.Equal("1.9億", Fmt.Tokens(188_000_000, "ja"));
        Assert.Equal("1.2兆", Fmt.Tokens(1_200_000_000_000, "ja"));
        Assert.Equal("124万", Fmt.MenuBarTokens(1_244_000, "ja"));

        // Same boundaries as zh, with Japanese units.
        Assert.Equal("1万", Fmt.Tokens(10_000, "ja"));
        Assert.Equal("1000万", Fmt.Tokens(10_000_000, "ja"));
        Assert.Equal("1億", Fmt.Tokens(99_995_000, "ja"));
        Assert.Equal("235億", Fmt.Tokens(23_500_000_000, "ja"));
        Assert.Equal("1000億", Fmt.Tokens(100_000_000_000, "ja"));
        Assert.Equal("-1.2万", Fmt.Tokens(-12_345, "ja"));
    }

    [Fact]
    public void TestTokensGermanMatchesSwift()
    {
        Assert.Equal("999", Fmt.Tokens(999, "de"));
        Assert.Equal("12,3k", Fmt.Tokens(12_345, "de"));
        Assert.Equal("188 Mio.", Fmt.Tokens(188_000_000, "de"));
        Assert.Equal("23,5 Mrd.", Fmt.Tokens(23_500_000_000, "de"));
        Assert.Equal("12,3k", Fmt.MenuBarTokens(12_345, "de"));

        Assert.Equal("1k", Fmt.Tokens(1000, "de"));
        Assert.Equal("1 Mio.", Fmt.Tokens(999_950, "de"));
        Assert.Equal("1000 Mrd.", Fmt.Tokens(1_000_000_000_000, "de"));
        Assert.Equal("-12,3k", Fmt.Tokens(-12_345, "de"));
    }

    [Fact]
    public void TestTokensSpanishMatchesSwift()
    {
        Assert.Equal("12,3k", Fmt.Tokens(12_345, "es"));
        Assert.Equal("1,2M", Fmt.Tokens(1_244_000, "es"));
        Assert.Equal("23,5MM", Fmt.Tokens(23_500_000_000, "es"));
        Assert.Equal("12,3k", Fmt.MenuBarTokens(12_345, "es"));
        Assert.Equal("1M", Fmt.Tokens(999_950, "es"));
        Assert.Equal("1000MM", Fmt.Tokens(1_000_000_000_000, "es"));
    }

    [Fact]
    public void TestTokensHindiFallsBackToEnglishAbbreviations()
    {
        Assert.Equal("12.3k", Fmt.Tokens(12_345, "hi"));
        Assert.Equal("188.0M", Fmt.Tokens(188_000_000, "hi"));
        Assert.Equal("23.5B", Fmt.Tokens(23_500_000_000, "hi"));
        Assert.Equal("12.3k", Fmt.MenuBarTokens(12_345, "hi"));
    }

    [Fact]
    public void TestTokensExistingLanguagesUnchanged()
    {
        Assert.Equal("1.2万", Fmt.Tokens(12_345, "zh-Hans"));
        Assert.Equal("1.9亿", Fmt.Tokens(188_000_000, "zh-Hans"));
        Assert.Equal("1.2万亿", Fmt.Tokens(1_200_000_000_000, "zh-Hans"));
        Assert.Equal("12,3k", Fmt.Tokens(12_345, "fr"));
        Assert.Equal("188M", Fmt.Tokens(188_000_000, "fr"));
        Assert.Equal("23,5Md", Fmt.Tokens(23_500_000_000, "fr"));
        Assert.Equal("12.3k", Fmt.Tokens(12_345, "en"));
    }

    [Fact]
    public void TestTokensAndMenuBarFollowAppLanguage()
    {
        SetLanguage("ja");
        Assert.Equal("1.2万", Fmt.Tokens(12_345));
        Assert.Equal("235億 tok", MenuBarText.Make(23_500_000_000, TimeRange.All));

        SetLanguage("de");
        Assert.Equal("12,3k", Fmt.Tokens(12_345));
        Assert.Equal("23,5 Mrd. tok", MenuBarText.Make(23_500_000_000, TimeRange.All));

        SetLanguage("es");
        Assert.Equal("23,5MM tok", MenuBarText.Make(23_500_000_000, TimeRange.All));

        SetLanguage("hi");
        Assert.Equal("12.3k", Fmt.Tokens(12_345));
        Assert.Equal("23.5B tok", MenuBarText.Make(23_500_000_000, TimeRange.All));

        // Compact menu-bar form (≥100 drops the decimal), same as Swift menuBarTokens.
        SetLanguage("ja");
        Assert.Equal("124万 tok", MenuBarText.Make(1_244_000, TimeRange.All));
    }

    // MARK: - Dates / weekdays / times follow the in-app language

    [Fact]
    public void TestCultureForMapsNewLanguages()
    {
        Assert.Equal("ja-JP", Fmt.CultureFor("ja").Name);
        Assert.Equal("de-DE", Fmt.CultureFor("de").Name);
        Assert.Equal("es-ES", Fmt.CultureFor("es").Name);
        Assert.Equal("hi-IN", Fmt.CultureFor("hi").Name);
        Assert.Equal("zh-Hans", Fmt.CultureFor("zh-Hans").Name);
        Assert.Equal("fr-FR", Fmt.CultureFor("fr").Name);
        Assert.Equal("en-US", Fmt.CultureFor("en").Name);
    }

    [Fact]
    public void TestMonthDayAndDayPerLanguage()
    {
        var date = new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("Oct 23", Fmt.MonthDay(date, TimeZoneInfo.Utc, "en"));
        Assert.Equal("10月23日", Fmt.MonthDay(date, TimeZoneInfo.Utc, "zh-Hans"));
        AssertEqualIgnoringAbbreviationDots("23 oct.", Fmt.MonthDay(date, TimeZoneInfo.Utc, "fr"));
        Assert.Equal("10月23日", Fmt.MonthDay(date, TimeZoneInfo.Utc, "ja"));
        Assert.Equal("23. Okt.", Fmt.MonthDay(date, TimeZoneInfo.Utc, "de"));
        AssertEqualIgnoringAbbreviationDots("23 oct.", Fmt.MonthDay(date, TimeZoneInfo.Utc, "es"));
        Assert.Equal("23 अक्तू॰", Fmt.MonthDay(date, TimeZoneInfo.Utc, "hi"));

        Assert.Equal("Oct 22, 2026", Fmt.Day("2026-10-22", "en"));
        Assert.Equal("2026年10月22日", Fmt.Day("2026-10-22", "zh-Hans"));
        Assert.Equal("2026年10月22日", Fmt.Day("2026-10-22", "ja"));
        Assert.Equal("22. Okt. 2026", Fmt.Day("2026-10-22", "de"));
        AssertEqualIgnoringAbbreviationDots("22 oct. 2026", Fmt.Day("2026-10-22", "fr"));
        AssertEqualIgnoringAbbreviationDots("22 oct. 2026", Fmt.Day("2026-10-22", "es"));
        Assert.Equal("22 अक्तू॰ 2026", Fmt.Day("2026-10-22", "hi"));
    }

    [Fact]
    public void TestHindiDatesUseAsciiDigits()
    {
        var day = Fmt.Day("2026-10-22", "hi");
        var monthDay = Fmt.MonthDay(new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc, "hi");
        foreach (var text in new[] { day, monthDay })
        {
            Assert.Contains(text, ch => ch >= '0' && ch <= '9');
            Assert.DoesNotContain(text, ch => ch >= '\u0966' && ch <= '\u096F'); // Devanagari digits
        }
    }

    [Fact]
    public void TestMonthDayFollowsAppLanguageNotSystemCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            SetLanguage("de");
            Assert.Equal("23. Okt.", Fmt.MonthDay(new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc, null));
            SetLanguage("ja");
            Assert.Equal("10月23日", Fmt.MonthDay(new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc, null));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void TestWeekdayTimePerLanguage()
    {
        SetLanguage("ja");
        Assert.Contains("土 10:40", SubscriptionValue.ResetText(FixedReset, TimeZoneInfo.Utc, FixedNow));

        SetLanguage("de");
        Assert.Equal("Reset in 1 T 0 h · Sa 10:40", SubscriptionValue.ResetText(FixedReset, TimeZoneInfo.Utc, FixedNow));

        SetLanguage("es");
        AssertEqualIgnoringAbbreviationDots("Se reinicia en 1d 0h · sáb. 10:40", SubscriptionValue.ResetText(FixedReset, TimeZoneInfo.Utc, FixedNow));

        SetLanguage("hi");
        var hi = SubscriptionValue.ResetText(FixedReset, TimeZoneInfo.Utc, FixedNow);
        // The AM marker is ICU data too ("am" on Windows 11, "पू" on macOS); only check up to the time.
        Assert.StartsWith("1d 0h में रीसेट · शनि 10:40", hi);
        Assert.DoesNotContain("Sat", hi);
        Assert.DoesNotContain("AM", hi);
        Assert.DoesNotContain(hi, ch => ch >= '\u0966' && ch <= '\u096F'); // ASCII digits only
    }

    [Fact]
    public void TestResetTextJapanese()
    {
        SetLanguage("ja");
        Assert.Equal("1日0時間後にリセット · 土 10:40",
            SubscriptionValue.ResetText(FixedReset, TimeZoneInfo.Utc, FixedNow));
    }

    [Fact]
    public void TestQuotaResetStampPerLanguage()
    {
        Assert.Equal("Sat, Oct 31 at 10:40", StampWith("en"));
        Assert.Equal("10月31日 周六 10:40", StampWith("zh-Hans"));
        Assert.Equal("10月31日(土) 10:40", StampWith("ja"));
        Assert.Equal("Sa, 31. Okt. 10:40", StampWith("de"));
        AssertEqualIgnoringAbbreviationDots("sáb., 31 oct. 10:40", StampWith("es"));
        AssertEqualIgnoringAbbreviationDots("sam. 31 oct. 10:40", StampWith("fr"));
        Assert.Equal("शनि, 31 अक्तू॰ 10:40", StampWith("hi"));
    }

    private string StampWith(string language)
    {
        SetLanguage(language);
        return QuotaResetRow.Stamp(FixedReset, TimeZoneInfo.Utc);
    }

    [Fact]
    public void TestHeatStripWeekLabelLocalized()
    {
        SetLanguage("de");
        Assert.StartsWith("12. Okt.", HeatStrip.WeekLabel(new DateTimeOffset(2026, 10, 12, 0, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc));
        SetLanguage("ja");
        Assert.StartsWith("10月12日", HeatStrip.WeekLabel(new DateTimeOffset(2026, 10, 12, 0, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc));
    }

    // Swift 的同月结束日用模板 "d"：中文、日文带「日」，其它语言只有数字。
    [Theory]
    [InlineData("zh-Hans", "10月12日–18日")]
    [InlineData("ja", "10月12日–18日")]
    [InlineData("en", "Oct 12–18")]
    [InlineData("de", "12. Okt.–18")]
    public void TestHeatStripWeekLabelSameMonthEndDay(string language, string expected)
    {
        SetLanguage(language);
        Assert.Equal(expected,
            HeatStrip.WeekLabel(new DateTimeOffset(2026, 10, 12, 0, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc));
    }

    // MARK: - Relative time

    [Theory]
    [InlineData("en", "1 week ago", "3 weeks ago", "in 2 weeks")]
    [InlineData("zh-Hans", "1 周前", "3 周前", "2 周后")]
    [InlineData("ja", "1週間前", "3週間前", "2週間後")]
    [InlineData("de", "vor 1 Woche", "vor 3 Wochen", "in 2 Wochen")]
    [InlineData("es", "hace 1 semana", "hace 3 semanas", "en 2 semanas")]
    [InlineData("hi", "1 सप्ताह पहले", "3 सप्ताह पहले", "2 सप्ताह में")]
    [InlineData("fr", "il y a 1 semaine", "il y a 3 semaines", "dans 2 semaines")]
    public void TestRelativeTextUsesWeeks(string language, string oneAgo, string threeAgo, string inTwo)
    {
        var now = new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(oneAgo, FamilyReportStatus.RelativeText(now.AddDays(-7), now, language));
        Assert.Equal(threeAgo, FamilyReportStatus.RelativeText(now.AddDays(-21), now, language));
        Assert.Equal(inTwo, FamilyReportStatus.RelativeText(now.AddDays(14), now, language));
    }

    [Fact]
    public void TestRelativeTextWeekBoundaries()
    {
        var now = new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("6 days ago", FamilyReportStatus.RelativeText(now.AddDays(-6), now, "en"));
        Assert.Equal("4 weeks ago", FamilyReportStatus.RelativeText(now.AddDays(-29), now, "en"));
        Assert.Equal("1 month ago", FamilyReportStatus.RelativeText(now.AddDays(-30), now, "en"));
    }

    [Fact]
    public void TestRelativeTextFrenchMonthHasNoPluralS()
    {
        var now = new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("il y a 2 mois", FamilyReportStatus.RelativeText(now.AddDays(-61), now, "fr"));
        Assert.Equal("il y a 3 jours", FamilyReportStatus.RelativeText(now.AddDays(-3), now, "fr"));
    }

    [Fact]
    public void TestRelativeTextNewLanguages()
    {
        var now = new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal("just now", FamilyReportStatus.RelativeText(now.AddSeconds(-30), now, "en"));
        Assert.Equal("たった今", FamilyReportStatus.RelativeText(now.AddSeconds(-30), now, "ja"));
        Assert.Equal("まもなく", FamilyReportStatus.RelativeText(now.AddSeconds(30), now, "ja"));
        Assert.Equal("gerade eben", FamilyReportStatus.RelativeText(now.AddSeconds(-30), now, "de"));
        Assert.Equal("in einem Moment", FamilyReportStatus.RelativeText(now.AddSeconds(30), now, "de"));
        Assert.Equal("justo ahora", FamilyReportStatus.RelativeText(now.AddSeconds(-30), now, "es"));
        Assert.Equal("en un momento", FamilyReportStatus.RelativeText(now.AddSeconds(30), now, "es"));
        Assert.Equal("अभी-अभी", FamilyReportStatus.RelativeText(now.AddSeconds(-30), now, "hi"));
        Assert.Equal("कुछ ही देर में", FamilyReportStatus.RelativeText(now.AddSeconds(30), now, "hi"));

        Assert.Equal("5分前", FamilyReportStatus.RelativeText(now.AddMinutes(-5), now, "ja"));
        Assert.Equal("2時間後", FamilyReportStatus.RelativeText(now.AddHours(2), now, "ja"));
        Assert.Equal("3日前", FamilyReportStatus.RelativeText(now.AddDays(-3), now, "ja"));
        Assert.Equal("2か月前", FamilyReportStatus.RelativeText(now.AddDays(-61), now, "ja"));
        Assert.Equal("1年後", FamilyReportStatus.RelativeText(now.AddDays(400), now, "ja"));

        Assert.Equal("vor 5 Minuten", FamilyReportStatus.RelativeText(now.AddMinutes(-5), now, "de"));
        Assert.Equal("in 1 Minute", FamilyReportStatus.RelativeText(now.AddMinutes(1), now, "de"));
        Assert.Equal("in 2 Stunden", FamilyReportStatus.RelativeText(now.AddHours(2), now, "de"));
        Assert.Equal("in 1 Tag", FamilyReportStatus.RelativeText(now.AddDays(1), now, "de"));
        Assert.Equal("vor 3 Tagen", FamilyReportStatus.RelativeText(now.AddDays(-3), now, "de"));
        Assert.Equal("vor 2 Monaten", FamilyReportStatus.RelativeText(now.AddDays(-61), now, "de"));
        Assert.Equal("in 1 Jahr", FamilyReportStatus.RelativeText(now.AddDays(400), now, "de"));

        Assert.Equal("hace 5 minutos", FamilyReportStatus.RelativeText(now.AddMinutes(-5), now, "es"));
        Assert.Equal("en 2 horas", FamilyReportStatus.RelativeText(now.AddHours(2), now, "es"));
        Assert.Equal("en 1 día", FamilyReportStatus.RelativeText(now.AddDays(1), now, "es"));
        Assert.Equal("hace 3 días", FamilyReportStatus.RelativeText(now.AddDays(-3), now, "es"));
        Assert.Equal("hace 2 meses", FamilyReportStatus.RelativeText(now.AddDays(-61), now, "es"));
        Assert.Equal("en 1 año", FamilyReportStatus.RelativeText(now.AddDays(400), now, "es"));

        Assert.Equal("5 मिनट पहले", FamilyReportStatus.RelativeText(now.AddMinutes(-5), now, "hi"));
        Assert.Equal("2 घंटे में", FamilyReportStatus.RelativeText(now.AddHours(2), now, "hi"));
        Assert.Equal("1 दिन में", FamilyReportStatus.RelativeText(now.AddDays(1), now, "hi"));
        Assert.Equal("3 दिन पहले", FamilyReportStatus.RelativeText(now.AddDays(-3), now, "hi"));
        Assert.Equal("2 महीने पहले", FamilyReportStatus.RelativeText(now.AddDays(-61), now, "hi"));
        Assert.Equal("1 साल में", FamilyReportStatus.RelativeText(now.AddDays(400), now, "hi"));
    }

    [Fact]
    public void TestRelativeTextFollowsAppLanguage()
    {
        var now = new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        SetLanguage("de");
        Assert.Equal("vor 5 Minuten", FamilyReportStatus.RelativeText(now.AddMinutes(-5), now, null));
        SetLanguage("hi");
        Assert.Equal("5 मिनट पहले", FamilyReportStatus.RelativeText(now.AddMinutes(-5), now, null));
    }

    // MARK: - Language selection & shared strings

    [Fact]
    public void TestSupportedLanguagesAndPickerList()
    {
        Assert.Equal(new[] { "en", "zh-Hans", "fr", "ja", "de", "es", "hi" }, L10n.SupportedLanguages);
        var pickerLanguages = AppLanguages.All.Select(l => l.RawValue()).Where(v => v != "system").ToList();
        Assert.Equal(L10n.SupportedLanguages, pickerLanguages);
        Assert.Equal("日本語", AppLanguage.Ja.DisplayName());
        Assert.Equal("Deutsch", AppLanguage.De.DisplayName());
        Assert.Equal("Español", AppLanguage.Es.DisplayName());
        Assert.Equal("हिन्दी", AppLanguage.Hi.DisplayName());
        foreach (var lang in L10n.SupportedLanguages)
        {
            Assert.NotNull(AppLanguages.Parse(lang));
            Assert.Equal(lang, AppLanguages.Parse(lang)!.Value.RawValue());
        }
    }

    [Fact]
    public void TestEffectiveLanguageAcceptsNewLanguages()
    {
        foreach (var lang in new[] { "ja", "de", "es", "hi" })
        {
            Assert.Equal(lang, L10n.EffectiveLanguage(lang));
            Assert.Equal(lang, L10n.EffectiveLanguage(lang.ToUpperInvariant()));
        }
    }

    [Fact]
    public void TestSystemLanguageMapsNewCultures()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var (culture, expected) in new[]
                     {
                         ("ja-JP", "ja"), ("de-DE", "de"), ("es-MX", "es"), ("hi-IN", "hi"),
                         ("zh-CN", "zh-Hans"), ("fr-CA", "fr"), ("en-US", "en"),
                     })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
                Assert.Equal(expected, L10n.SystemLanguage);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void TestNewLanguageStringTablesHaveSameKeysAsEnglish()
    {
        var en = L10n.AllStrings("en");
        Assert.NotNull(en);
        Assert.True(en!.Count >= 679, $"unexpectedly few English keys: {en.Count}");
        foreach (var lang in new[] { "ja", "de", "es", "hi" })
        {
            var table = L10n.AllStrings(lang);
            Assert.NotNull(table);
            Assert.Equal(en.Keys.OrderBy(k => k, StringComparer.Ordinal), table!.Keys.OrderBy(k => k, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void TestPositionalArgumentsInNewLanguages()
    {
        Assert.Equal("このリポジトリ：今サイクルのClaude Max 5x使用量の37%",
            L10n.TrL("ja", "project.cycle_share", "37%", "Claude Max 5x"));
        Assert.Equal("Dieses Repo: 37% der Claude Max 5x-Nutzung in diesem Zyklus",
            L10n.TrL("de", "project.cycle_share", "37%", "Claude Max 5x"));
        Assert.Equal("Este repo: 37% de tu uso de Claude Max 5x en este ciclo",
            L10n.TrL("es", "project.cycle_share", "37%", "Claude Max 5x"));
        Assert.Equal("यह रिपॉज़िटरी: इस साइकिल के आपके Claude Max 5x उपयोग का 37%",
            L10n.TrL("hi", "project.cycle_share", "37%", "Claude Max 5x"));
        Assert.Equal("A का फ़्लैट शुल्क B है। इस बिलिंग साइकिल का API-समतुल्य खर्च C है, यानी फ़्लैट शुल्क का D। यह अतिरिक्त शुल्क नहीं है।",
            L10n.TrL("hi", "overview.sub_help_multiplier", "A", "B", "C", "D"));
    }

    [Fact]
    public void TestWindowsOverridesCoverNewLanguages()
    {
        Assert.Equal("アップデート", WindowsL10n.TrL("ja", "update.section"));
        Assert.Equal("Actualizaciones", WindowsL10n.TrL("es", "update.section"));
        // 外观一行改用 Mac 共享的键（不再有 Windows 覆盖），新语言同样有译文。
        Assert.Equal("Erscheinungsbild", WindowsL10n.TrL("de", "settings.appearance"));
        Assert.Equal("दिखावट", WindowsL10n.TrL("hi", "settings.appearance"));
        // %% stays a literal percent sign; German keeps its space before %.
        Assert.Equal("Kanjo 0.6.21 wird heruntergeladen… 42 %",
            WindowsL10n.TrL("de", "update.downloading", "0.6.21", 42));
        Assert.Equal("Kanjo 0.6.21 をダウンロード中… 42%",
            WindowsL10n.TrL("ja", "update.downloading", "0.6.21", 42));
        Assert.Equal("Kanjo 0.6.21 डाउनलोड हो रहा है… 42%",
            WindowsL10n.TrL("hi", "update.downloading", "0.6.21", 42));
    }

    [Fact]
    public void TestCompactResetTextPerLanguage()
    {
        // Agent rows show the compact form (no "Resets in" prefix), like Swift compactResetText.
        Assert.Equal("1d 0h · Sat 10:40 AM", SubscriptionValue.CompactResetText(FixedReset, TimeZoneInfo.Utc, FixedNow, "en"));
        Assert.Equal("1日0時間 · 土 10:40", SubscriptionValue.CompactResetText(FixedReset, TimeZoneInfo.Utc, FixedNow, "ja"));
        Assert.Equal("1 T 0 h · Sa 10:40", SubscriptionValue.CompactResetText(FixedReset, TimeZoneInfo.Utc, FixedNow, "de"));
        AssertEqualIgnoringAbbreviationDots("1d 0h · sáb. 10:40", SubscriptionValue.CompactResetText(FixedReset, TimeZoneInfo.Utc, FixedNow, "es"));
        Assert.StartsWith("1d 0h · शनि 10:40", SubscriptionValue.CompactResetText(FixedReset, TimeZoneInfo.Utc, FixedNow, "hi"));
        AssertEqualIgnoringAbbreviationDots("1 j 0 h · sam. 10:40", SubscriptionValue.CompactResetText(FixedReset, TimeZoneInfo.Utc, FixedNow, "fr"));
    }

    [Fact]
    public void TestQuotaRowsCarryCompactDetail()
    {
        var window = new QuotaWindow("2026-10-31T10:40:00Z", 168, 50,
            "2026-10-30T15:40:00Z", 5, 25, "cache", null);
        var rows = SubscriptionValue.QuotaRows(window, TimeZoneInfo.Utc, FixedNow, "ja");
        Assert.Equal(2, rows.Count);
        // Same day reset -> only time in the absolute part.
        Assert.Equal("5時間0分後にリセット · 15:40", rows[0].Detail);
        Assert.Equal("5時間0分 · 15:40", rows[0].CompactDetailText);
        // Next-day reset -> weekday + time.
        Assert.Equal("1日0時間後にリセット · 土 10:40", rows[1].Detail);
        Assert.Equal("1日0時間 · 土 10:40", rows[1].CompactDetailText);
    }

    [Fact]
    public void TestGermanQuotaWindowKeepsNumberAndUnitTogether()
    {
        // Non-breaking space keeps "168 h" from wrapping between 168 and h.
        var text = L10n.TrL("de", "settings.quota_window_since", "Sa, 31. Okt. 10:40", 168);
        Assert.Equal("Fenster seit Sa, 31. Okt. 10:40 · 168\u00a0h", text);
        Assert.DoesNotContain("168 h", text);
    }
}
