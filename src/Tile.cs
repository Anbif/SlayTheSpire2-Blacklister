using System;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace CardBlacklist2;

// Eine Kachel der Ansicht: eine ganze Karte, ein kleineres Relikt-/Trankbild
// oder ein Ereignisbild. Karten und Ereignisbilder sind aufwendig und existieren nur, solange die Kachel im sichtbaren Bereich liegt.
class Tile
{
    public const int Gap = 10;
    const float CardScale = 0.64f;

    // Alle Größen füllen dieselbe Breite
    public static int Columns(Kind kind) => kind switch { Kind.Card => 6, Kind.Event => 4, _ => 10 };
    public static Vector2 Size(Kind kind) => kind switch
    {
        Kind.Card => new(206, 284),
        Kind.Event => new(316, 236),
        _ => new(120, 150)
    };

    public readonly Control Root = new();
    public readonly Button Button = new() { ToggleMode = true, FocusMode = Control.FocusModeEnum.None };
    public readonly Item Item;
    public readonly string Group;
    public string Id => Item.Id;
    public string Title => Item.Title;

    readonly Control _art = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
    readonly Label _mark = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly Rect2 _picture;
    NCard? _node;
    TextureRect? _icon;
    bool _failed;

    static StyleBoxFlat Border(Color color, int width)
    {
        var box = new StyleBoxFlat { DrawCenter = false, BorderColor = color };
        box.SetBorderWidthAll(width);
        box.SetCornerRadiusAll(8);
        return box;
    }

    public Tile(Item item, string group)
    {
        Item = item;
        Group = group;
        var size = Size(item.Kind);
        Root.CustomMinimumSize = size;
        _picture = item.Kind == Kind.Event ? new Rect2(5, 5, 306, 192) : new Rect2(16, 8, 88, 88);
        if (item.Kind == Kind.Card) _art.Position = size / 2;
        else
        {
            // Umbruch zuerst: Godot merkt sich die Mindestbreite beim ersten Setzen von Position oder Größe,
            // ohne Umbruch wäre das die ganze Textbreite und lange Namen liefen ineinander
            var name = new Label
            {
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                ClipText = true,
                MaxLinesVisible = 2,
                Text = item.Title,
                HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Position = new Vector2(2, _picture.End.Y + 4),
                Size = new Vector2(size.X - 4, size.Y - _picture.End.Y - 6)
            };
            name.AddThemeFontSizeOverride("font_size", item.Kind == Kind.Event ? 20 : 16);
            _art.AddChild(name);
            _mark.AddThemeFontSizeOverride("font_size", item.Kind == Kind.Event ? 26 : 18);
            Button.MouseEntered += ShowTips;
            Button.MouseExited += () => NHoverTipSet.Remove(Button);
        }

        _mark.AddThemeConstantOverride("outline_size", 10);
        _mark.AddThemeColorOverride("font_outline_color", Colors.Black);
        Button.Disabled = !item.Selectable;
        var red = new Color(0.9f, 0.2f, 0.2f);
        foreach (var (state, style) in new (string, StyleBox)[]
        {
            ("normal", new StyleBoxEmpty()), ("disabled", new StyleBoxEmpty()),
            ("hover", Border(Colors.White, 3)), ("pressed", Border(red, 4)),
            ("hover_pressed", Border(new Color(1, 0.6f, 0.6f), 4))
        })
            Button.AddThemeStyleboxOverride(state, style);

        // Der Knopf liegt obenauf und fängt alle Klicks ab
        foreach (var child in new Control[] { _art, _mark, Button })
        {
            Root.AddChild(child);
            if (child != _art) child.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        }
        SetBlocked(false);
    }

    public void SetBlocked(bool blocked)
    {
        Button.SetPressedNoSignal(blocked);
        _art.Modulate = blocked ? new Color(0.35f, 0.35f, 0.35f)
            : Button.Disabled ? new Color(0.6f, 0.6f, 0.6f) : Colors.White;
        _mark.AddThemeColorOverride("font_color", blocked ? new Color(1, 0.4f, 0.4f) : Colors.White);
        var text = blocked ? Lang.T("GESPERRT", "BLOCKED") : Button.Disabled ? Lang.T("Nicht sperrbar", "Can't be blocked") : "";
        _mark.Text = _failed && Item.Kind == Kind.Card ? $"{Title}\n{text}" : text;
        _mark.AutowrapMode = _failed ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
    }

    // Der originale Hinweis des Spiels mit der Beschreibung
    void ShowTips()
    {
        try
        {
            NHoverTipSet.Remove(Button);
            NHoverTipSet.CreateAndShow(Button, Item.Tips!(), HoverTip.GetHoverTipAlignment(Button));
        }
        catch (Exception e) { GD.PrintErr($"[CardBlacklist2] {Id}: {e}"); }
    }

    void LoadIcon()
    {
        if (_icon != null || _failed) return;
        try
        {
            _icon = new TextureRect
            {
                Texture = Item.Icon!(),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                Position = _picture.Position,
                Size = _picture.Size,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            _art.AddChild(_icon);
        }
        catch (Exception e)
        {
            GD.PrintErr($"[CardBlacklist2] {Id}: {e}");
            _failed = true; // der Name steht ohnehin unter dem Bild
        }
    }

    public void Show(bool show)
    {
        if (Item.Kind != Kind.Card)
        {
            if (show) LoadIcon();
            else if (Item.Kind == Kind.Event)
            {
                // Ereignisbilder sind riesig, daher gleich wieder freigeben
                _icon?.QueueFree();
                _icon = null;
            }
            return;
        }
        if (!show)
        {
            // Gibt die Karte an den Vorrat des Spiels zurück
            _node?.QueueFreeSafely();
            _node = null;
            return;
        }
        if (_node != null || _failed) return;
        try
        {
            _node = NCard.Create(Item.Card!);
            if (_node == null) return;
            _node.Scale = Vector2.One * CardScale;
            _art.AddChild(_node);
            _node.UpdateVisuals(PileType.None, CardPreviewMode.Normal);
        }
        catch (Exception e)
        {
            // Dann wenigstens den Namen zeigen
            GD.PrintErr($"[CardBlacklist2] {Id}: {e}");
            _failed = true;
            _node?.QueueFreeSafely();
            _node = null;
            SetBlocked(Button.ButtonPressed);
        }
    }
}
