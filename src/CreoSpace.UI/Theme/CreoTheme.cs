using MudBlazor;

namespace CreoSpace.UI.Theme;

/// <summary>
/// The CREO SPACE design system, centrally defined (§25): white surfaces on a cool grey canvas,
/// carbon-black navigation and primary actions, electric lime (#D4FF00) reserved for emphasis,
/// Poppins throughout, rounded cards with hairline borders.
/// </summary>
public static class CreoTheme
{
    public const string Lime = "#D4FF00";
    public const string Carbon = "#111111";
    public const string Canvas = "#F2F3F5";
    public const string Border = "#E7E7E7";

    private static readonly string[] Font = ["Poppins", "system-ui", "-apple-system", "Segoe UI", "Roboto", "sans-serif"];

    public static MudTheme Theme { get; } = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = Carbon,
            PrimaryContrastText = "#FFFFFF",
            Secondary = Lime,
            SecondaryContrastText = Carbon,
            Tertiary = "#5B5BD6",
            Background = Canvas,
            BackgroundGray = Canvas,
            Surface = "#FFFFFF",
            AppbarBackground = "rgba(242,243,245,0)",
            AppbarText = "#171717",
            DrawerBackground = Carbon,
            DrawerText = "#FFFFFF",
            DrawerIcon = "#A3A3A3",
            TextPrimary = "#171717",
            TextSecondary = "#737373",
            TextDisabled = "#A3A3A3",
            ActionDefault = "#171717",
            LinesDefault = Border,
            LinesInputs = "#D9D9D9",
            TableLines = Border,
            Divider = Border,
            DividerLight = "#F0F0F0",
            Success = "#16A34A",
            Warning = "#D97706",
            Error = "#DC2626",
            Info = "#2563EB",
            Dark = Carbon,
            OverlayLight = "rgba(17,17,17,0.35)",
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "14px",
            DrawerWidthLeft = "240px",
            AppbarHeight = "72px",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = Font, FontSize = ".875rem", FontWeight = "400", LineHeight = "1.5", LetterSpacing = "0" },
            H1 = new H1Typography { FontFamily = Font, FontSize = "2rem", FontWeight = "500", LineHeight = "1.2", LetterSpacing = "-.02em" },
            H2 = new H2Typography { FontFamily = Font, FontSize = "1.625rem", FontWeight = "500", LineHeight = "1.25", LetterSpacing = "-.015em" },
            H3 = new H3Typography { FontFamily = Font, FontSize = "1.375rem", FontWeight = "500", LineHeight = "1.3", LetterSpacing = "-.01em" },
            H4 = new H4Typography { FontFamily = Font, FontSize = "1.125rem", FontWeight = "500", LineHeight = "1.35", LetterSpacing = "0" },
            H5 = new H5Typography { FontFamily = Font, FontSize = "1rem", FontWeight = "500", LineHeight = "1.4", LetterSpacing = "0" },
            H6 = new H6Typography { FontFamily = Font, FontSize = ".9375rem", FontWeight = "500", LineHeight = "1.4", LetterSpacing = "0" },
            Subtitle1 = new Subtitle1Typography { FontFamily = Font, FontSize = ".9375rem", FontWeight = "500", LineHeight = "1.5", LetterSpacing = "0" },
            Subtitle2 = new Subtitle2Typography { FontFamily = Font, FontSize = ".8125rem", FontWeight = "500", LineHeight = "1.5", LetterSpacing = "0" },
            Body1 = new Body1Typography { FontFamily = Font, FontSize = ".875rem", FontWeight = "400", LineHeight = "1.55", LetterSpacing = "0" },
            Body2 = new Body2Typography { FontFamily = Font, FontSize = ".8125rem", FontWeight = "400", LineHeight = "1.5", LetterSpacing = "0" },
            Button = new ButtonTypography { FontFamily = Font, FontSize = ".8125rem", FontWeight = "500", LineHeight = "1.5", LetterSpacing = "0", TextTransform = "none" },
            Caption = new CaptionTypography { FontFamily = Font, FontSize = ".75rem", FontWeight = "400", LineHeight = "1.45", LetterSpacing = "0" },
            Overline = new OverlineTypography { FontFamily = Font, FontSize = ".6875rem", FontWeight = "500", LineHeight = "1.5", LetterSpacing = ".06em", TextTransform = "uppercase" },
        },
        Shadows = new Shadow(),
    };
}
