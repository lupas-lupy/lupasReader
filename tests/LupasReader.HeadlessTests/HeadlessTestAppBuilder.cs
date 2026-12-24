using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(LupasReader.HeadlessTests.HeadlessTestAppBuilder))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace LupasReader.HeadlessTests;

/// <summary>
/// Minimal Avalonia Application for headless UI tests.
/// Loads FluentTheme, AppStyles, and theme brushes without opening production SQLite DB
/// or launching background cleanup tasks.
/// </summary>
public sealed class TestAvaloniaApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;

        Resources.ThemeDictionaries[ThemeVariant.Dark] = CreateDarkResources();
        Resources.ThemeDictionaries[ThemeVariant.Light] = CreateLightResources();

        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://Avalonia.Controls.ColorPicker/"))
        {
            Source = new Uri("avares://Avalonia.Controls.ColorPicker/Themes/Fluent/Fluent.xaml")
        });
        Styles.Add(new StyleInclude(new Uri("avares://LupasReader/"))
        {
            Source = new Uri("avares://LupasReader/Styles/AppStyles.axaml")
        });
    }

    private static ResourceDictionary CreateDarkResources() => new()
    {
        ["BgPrimaryBrush"] = Brush("#12121a"),
        ["BgSecondaryBrush"] = Brush("#1a1a2e"),
        ["BgTertiaryBrush"] = Brush("#22223b"),
        ["BgPanelBrush"] = Brush("#1e1e30"),
        ["BgToolbarBrush"] = Brush("#16162a"),
        ["BgHoverBrush"] = Brush("#2a2a44"),
        ["BgActiveBrush"] = Brush("#3a3a5c"),
        ["BgCardBrush"] = Brush("#1e1e30"),
        ["BgInputBrush"] = Brush("#252540"),
        ["FilterActiveBgBrush"] = Brush("#1E4D2B"),
        ["FilterActiveHoverBgBrush"] = Brush("#255E35"),
        ["FilterActiveBorderBrush"] = Brush("#4ADE80"),
        ["AccentBrush"] = Brush("#7c5cbf"),
        ["AccentLightBrush"] = Brush("#9d7dd9"),
        ["AccentDarkBrush"] = Brush("#5a3f9e"),
        ["TextPrimaryBrush"] = Brush("#e8e8f0"),
        ["TextSecondaryBrush"] = Brush("#9898b8"),
        ["TextMutedBrush"] = Brush("#5a5a7a"),
        ["BorderSubtleBrush"] = Brush("#14FFFFFF"),
        ["ReaderBgDefaultBrush"] = Brush("#0d0d16"),
        ["ProgressBgBrush"] = Brush("#2a2a44"),
        ["TitlebarBgBrush"] = Brush("#0f0f1e"),
        ["TitlebarTextBrush"] = Brush("#c0c0d8")
    };

    private static ResourceDictionary CreateLightResources() => new()
    {
        ["BgPrimaryBrush"] = Brush("#f5f5fa"),
        ["BgSecondaryBrush"] = Brush("#eeeef5"),
        ["BgTertiaryBrush"] = Brush("#e4e4ee"),
        ["BgPanelBrush"] = Brush("#f0f0f8"),
        ["BgToolbarBrush"] = Brush("#e8e8f2"),
        ["BgHoverBrush"] = Brush("#d8d8ea"),
        ["BgActiveBrush"] = Brush("#c8c8e0"),
        ["BgCardBrush"] = Brush("#ffffff"),
        ["BgInputBrush"] = Brush("#ffffff"),
        ["FilterActiveBgBrush"] = Brush("#C8F0D2"),
        ["FilterActiveHoverBgBrush"] = Brush("#B5E8C2"),
        ["FilterActiveBorderBrush"] = Brush("#2E9E52"),
        ["AccentBrush"] = Brush("#6b48b8"),
        ["AccentLightBrush"] = Brush("#8060d0"),
        ["AccentDarkBrush"] = Brush("#4f30a0"),
        ["TextPrimaryBrush"] = Brush("#1a1a2e"),
        ["TextSecondaryBrush"] = Brush("#4a4a6a"),
        ["TextMutedBrush"] = Brush("#8888aa"),
        ["BorderSubtleBrush"] = Brush("#1A000000"),
        ["ReaderBgDefaultBrush"] = Brush("#d0d0d8"),
        ["ProgressBgBrush"] = Brush("#d0d0e0"),
        ["TitlebarBgBrush"] = Brush("#e0e0ee"),
        ["TitlebarTextBrush"] = Brush("#2a2a4a")
    };

    private static ImmutableSolidColorBrush Brush(string hex)
        => new(Color.Parse(hex));
}

public sealed class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<TestAvaloniaApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont();
}
