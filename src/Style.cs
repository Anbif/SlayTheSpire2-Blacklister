using System;
using Godot;
using MegaCrit.Sts2.Core.Helpers;

namespace CardBlacklist2;

// Schriften, Farben und Flächen des Spiels für unsere eigenen Bedienelemente
static class Style
{
    static T? Load<T>(string path) where T : class
    {
        try
        {
            if (ResourceLoader.Load(path) is T resource) return resource;
            GD.PrintErr("[CardBlacklist2] missing: " + path);
        }
        catch (Exception e) { GD.PrintErr($"[CardBlacklist2] {path}: {e}"); }
        return null;
    }

    static StyleBox Plate(Texture2D? texture, float brightness)
    {
        StyleBox box = texture != null
            ? new StyleBoxTexture { Texture = texture, ModulateColor = new Color(brightness, brightness, brightness) }
            : new StyleBoxFlat { BgColor = new Color(0.25f, 0.55f, 0.57f) * brightness };
        box.ContentMarginLeft = box.ContentMarginRight = 16;
        box.ContentMarginTop = box.ContentMarginBottom = 7;
        return box;
    }

    public static Theme Theme()
    {
        var theme = new Theme { DefaultFontSize = 22 };
        if (Load<Font>("res://themes/kreon_regular_glyph_space_one.tres") is { } regular) theme.DefaultFont = regular;
        if (Load<Font>("res://themes/kreon_bold_glyph_space_one.tres") is { } bold) theme.SetFont("font", "Button", bold);

        // Dieselbe Platte wie bei den Sortierknöpfen der Kartenbibliothek
        var plate = Load<Texture2D>("res://images/ui/reward_screen/reward_item_button.png");
        theme.SetStylebox("normal", "Button", Plate(plate, 0.6f));
        theme.SetStylebox("hover", "Button", Plate(plate, 0.85f));
        theme.SetStylebox("pressed", "Button", Plate(plate, 1.1f));
        theme.SetStylebox("hover_pressed", "Button", Plate(plate, 1.2f));
        theme.SetStylebox("disabled", "Button", Plate(plate, 0.35f));
        theme.SetStylebox("focus", "Button", new StyleBoxEmpty());
        foreach (var name in new[] { "font_color", "font_focus_color" })
            theme.SetColor(name, "Button", StsColors.cream);
        foreach (var name in new[] { "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
            theme.SetColor(name, "Button", StsColors.gold);
        theme.SetColor("font_outline_color", "Button", new Color(0, 0, 0, 0.5f));
        theme.SetConstant("outline_size", "Button", 8);
        theme.SetColor("font_color", "Label", StsColors.cream);
        return theme;
    }

    // Fläche wie die Seitenleiste der Kartenbibliothek
    public static StyleBoxFlat Sidebar()
    {
        var box = new StyleBoxFlat
        {
            BgColor = new Color(0.182f, 0.2604f, 0.28f, 0.5f),
            BorderColor = new Color(0.2346f, 0.326f, 0.34f),
            BorderWidthRight = 4
        };
        box.SetContentMarginAll(16);
        return box;
    }

    public static Label Title(string text)
    {
        var label = new Label { Text = text };
        if (Load<Font>("res://themes/kreon_bold_glyph_space_one.tres") is { } bold) label.AddThemeFontOverride("font", bold);
        label.AddThemeFontSizeOverride("font_size", 30);
        label.AddThemeColorOverride("font_color", StsColors.gold);
        label.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.5f));
        label.AddThemeConstantOverride("outline_size", 12);
        return label;
    }

    // Der rote Papierkorb aus der Profilauswahl
    public static Button Trash()
    {
        var button = new Button { ExpandIcon = true, FocusMode = Control.FocusModeEnum.None };
        if (Load<Texture2D>("res://images/packed/main_menu/delete_button.png") is { } icon) button.Icon = icon;
        else button.Text = "×";
        foreach (var state in new[] { "normal", "hover", "pressed", "disabled", "hover_pressed" })
            button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        button.AddThemeColorOverride("icon_normal_color", new Color(0.85f, 0.85f, 0.85f));
        button.AddThemeColorOverride("icon_hover_color", new Color(1.2f, 1.2f, 1.2f));
        return button;
    }
}
