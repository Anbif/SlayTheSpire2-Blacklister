using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.addons.mega_text;
using static CardBlacklist2.Lang;

namespace CardBlacklist2;

static class Ui
{
    static Node? _layer;
    static Action? _onClose;
    // Zuletzt gewählte Kartengruppe, bleibt beim Preset-Wechsel erhalten
    static string _group = "";
    static string AllCards => T("Alle Karten", "All cards");
    static string PresetPath => ProjectSettings.GlobalizePath("user://card_blacklist_presets.json");

    static Dictionary<string, HashSet<string>> Load()
    {
        try
        {
            if (File.Exists(PresetPath))
                return JsonSerializer.Deserialize<Dictionary<string, HashSet<string>>>(File.ReadAllText(PresetPath)) ?? new();
        }
        catch (Exception e) { GD.PrintErr("[CardBlacklist2] " + e); }
        return new();
    }

    static void Save(Dictionary<string, HashSet<string>> presets) =>
        File.WriteAllText(PresetPath, JsonSerializer.Serialize(presets));

    public static void Close()
    {
        _onClose?.Invoke();
        _onClose = null;
        if (_layer != null && GodotObject.IsInstanceValid(_layer)) _layer.QueueFree();
        _layer = null;
    }

    static ColorRect Shade(float alpha)
    {
        var shade = new ColorRect { Color = new Color(0, 0, 0, alpha) };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        return shade;
    }

    // Abgedunkelter Hintergrund mit einem Kasten in der Mitte, liegt über allem und blockiert Klicks aufs Spiel
    static VBoxContainer Open()
    {
        Close();
        var shade = Shade(0.85f);
        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(1200, 0), Theme = Style.Theme() };
        center.AddChild(box);
        shade.AddChild(center);
        Cover(shade);
        return box;
    }

    static void Cover(Control shade)
    {
        _layer = new CanvasLayer { Layer = 100 };
        _layer.AddChild(shade);
        Mod.Tree.Root.CallDeferred(Node.MethodName.AddChild, _layer);
    }

    // Fenster über das ganze Bild, aber unter den Hinweisen und Popups des Spiels
    static Control OpenFull()
    {
        Close();
        var shade = Shade(0.9f);
        shade.Theme = Style.Theme();
        if (NGame.Instance is not { HoverTipsContainer: { } tips } game)
        {
            Cover(shade);
            return shade;
        }
        _layer = shade;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(shade) || shade.IsQueuedForDeletion()) return;
            game.AddChild(shade);
            game.MoveChild(shade, tips.GetIndex());
        }).CallDeferred();
        return shade;
    }

    const int ArrowHeight = 128; // so viel Platz braucht der Pfeil am unteren Ende der Seitenleiste

    // Der originale Zurück-Pfeil des Spiels (reagiert auch auf Esc und Controller)
    static void AddBack(Control root)
    {
        try
        {
            var back = ResourceLoader.Load<PackedScene>("res://scenes/ui/back_button.tscn").Instantiate<NBackButton>();
            // Aus seiner Lage in der Szene berechnet der Pfeil beim Start, wohin er hereinfährt
            var down = -20 - back.OffsetBottom;
            (back.OffsetTop, back.OffsetBottom) = (back.OffsetTop + down, back.OffsetBottom + down);
            back.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ => Close()));
            // Startet ausgeblendet und fährt erst nach Enable() herein
            back.Ready += () => Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(back) && back.IsInsideTree()) back.Enable();
            }).CallDeferred();
            root.AddChild(back);
        }
        catch (Exception e)
        {
            GD.PrintErr("[CardBlacklist2] " + e);
            var button = Btn(root, T("Zurück", "Back"), Close);
            button.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
            (button.OffsetLeft, button.OffsetRight, button.OffsetTop, button.OffsetBottom) = (16, 176, -80, -30);
        }
    }

    static Button Btn(Node parent, string text, Action action)
    {
        var button = new Button { Text = text };
        button.Pressed += action;
        parent.AddChild(button);
        return button;
    }

    public static void Choose(Action<IEnumerable<string>> chosen)
    {
        var box = Open();
        box.AddChild(Style.Title(T("Blacklist für diesen Run wählen", "Choose a blacklist for this run")));
        Btn(box, $"{T("Keine Blacklist", "No blacklist")} ({ActiveText(Array.Empty<string>())})", () => { Close(); chosen(Array.Empty<string>()); });
        foreach (var (name, cards) in Load())
            Btn(box, $"{name} ({ActiveText(cards)})", () => { Close(); chosen(cards); });
    }

    // Erst wenn alle gewählt haben, geht es weiter
    static Label? _waiting;
    public static void Wait(int count)
    {
        if (_waiting == null || !GodotObject.IsInstanceValid(_waiting) || _waiting.IsQueuedForDeletion())
        {
            _waiting = Style.Title("");
            Open().AddChild(_waiting);
        }
        _waiting.Text = count == 1 ? T("Ein Mitspieler wählt noch seine Blacklist …", "One player is still choosing a blacklist …")
            : T($"{count} Mitspieler wählen noch ihre Blacklist …", $"{count} players are still choosing a blacklist …");
    }

    public static void StopWaiting()
    {
        if (_waiting == null) return;
        _waiting = null;
        Close();
    }

    // Ein Knopf pro Charakter, dazu graue Karten, Flüche, Relikte, Tränke und Ereignisse.
    // Statuskarten fehlen absichtlich: Gegner verteilen sie gezielt, eine Sperre bliebe wirkungslos.
    static List<(string Name, Kind Kind, CardPoolModel? Pool)> Groups()
    {
        var groups = ModelDb.AllCharacters
            .Select(c => (c.Title.GetFormattedText(), Kind.Card, (CardPoolModel?)c.CardPool)).ToList();
        groups.Add((T("Graue Karten", "Colorless cards"), Kind.Card, ModelDb.CardPool<ColorlessCardPool>()));
        groups.Add((T("Flüche", "Curses"), Kind.Card, ModelDb.CardPool<CurseCardPool>()));
        // Karten aus dem Card Creator, falls der Mod da ist und es welche gibt
        if (CustomPool is { } custom && custom.AllCards.Any()) groups.Add((T("Eigene Karten", "Custom cards"), Kind.Card, custom));
        groups.Add((T("Relikte", "Relics"), Kind.Relic, null));
        if (Items.OwnRelics.Any()) groups.Add((T("Eigene Relikte", "Custom relics"), Kind.Relic, CustomPool));
        groups.Add((T("Ahnen-Belohnungen", "Ancient rewards"), Kind.Ancient, null));
        groups.Add((T("Tränke", "Potions"), Kind.Potion, null));
        groups.Add((T("Ereignisse", "Events"), Kind.Event, null));
        return groups;
    }

    public static CardPoolModel? CustomPool => ModelDb.GetByIdOrNull<CardPoolModel>(
        new ModelId(ModelDb.GetCategory(typeof(CardPoolModel)), "CUSTOM_CARD_POOL"));

    // Ereignisse und Ahnen-Belohnungen kommen schon geordnet, alles andere nach Namen
    static IEnumerable<Item> ItemsOf(Kind kind, CardPoolModel? pool) => kind switch
    {
        Kind.Event => Events.ToItems(),
        Kind.Ancient => Ancients.ToItems(),
        _ => Plain(kind, pool).OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase)
    };

    static IEnumerable<Item> Plain(Kind kind, CardPoolModel? pool) => kind switch
    {
        Kind.Relic => (pool == null ? Items.Relics().Except(Items.OwnRelics) : Items.OwnRelics).Select(r => new Item(kind, Items.Key(r), r.Title.GetFormattedText(), true,
            () => r.DynamicDescription.GetFormattedText(), null, () => r.Icon, () => r.HoverTips)),
        Kind.Potion => Items.Potions().Select(p => new Item(kind, Items.Key(p), p.Title.GetFormattedText(), true,
            () => p.DynamicDescription.GetFormattedText(), null, () => p.Image, () => p.HoverTips)),
        _ => pool!.AllCards.Where(c => c.ShouldShowInCardLibrary)
            .Select(c => new Item(kind, c.Id.Entry, c.Title, Selectable(c),
                () => c.GetDescriptionForPile(PileType.None), c))
    };

    // Filterknöpfe aus dem Kompendium, es ist immer genau einer aktiv
    static void AddFilters(Node parent, List<(string Name, Kind Kind, CardPoolModel? Pool)> groups, Action changed)
    {
        var buttons = new Dictionary<string, NCardPoolFilter>();
        try
        {
            var scene = ResourceLoader.Load<PackedScene>("res://scenes/screens/card_library/library_pool_toggle.tscn");
            foreach (var (name, kind, pool) in groups.Prepend((AllCards, Kind.Card, null)))
            {
                var button = scene.Instantiate<NCardPoolFilter>();
                buttons[name] = button;
                var icon = FilterIcon(kind, pool);
                button.GetNode<TextureRect>("Image").Texture = icon;
                button.GetNode<TextureRect>("Image/Shadow").Texture = icon;
                button.TooltipText = name;
                // Der Zustand lässt sich erst setzen, wenn der Knopf im Spiel hängt
                button.Ready += () => button.IsSelected = name == _group;
                button.Connect(NCardPoolFilter.SignalName.Toggled, Callable.From<NCardPoolFilter>(_ =>
                {
                    _group = name;
                    foreach (var (other, b) in buttons)
                        if (b.IsSelected != (other == name)) b.IsSelected = other == name;
                    changed();
                }));
            }
            foreach (var button in buttons.Values) parent.AddChild(button);
        }
        catch (Exception e)
        {
            GD.PrintErr("[CardBlacklist2] " + e);
            foreach (var button in buttons.Values) button.QueueFree();
            var group = new ButtonGroup();
            foreach (var name in groups.Select(g => g.Name).Prepend(AllCards))
            {
                var button = Btn(parent, name, () => { _group = name; changed(); });
                button.ToggleMode = true;
                button.ButtonGroup = group;
                button.ButtonPressed = name == _group;
            }
        }
    }

    static Texture2D FilterIcon(Kind kind, CardPoolModel? pool)
    {
        var character = ModelDb.AllCharacters.FirstOrDefault(c => c.CardPool == pool);
        if (character != null) return character.IconTexture;
        if (kind == Kind.Ancient) return ModelDb.AncientEvent<MegaCrit.Sts2.Core.Models.Events.Neow>().MapIcon;
        var path = (kind, pool) switch
        {
            (Kind.Relic, not null) => "atlases/relic_atlas.sprites/circlet.tres",
            (Kind.Relic, _) => "atlases/relic_atlas.sprites/anchor.tres",
            (Kind.Potion, _) => "atlases/potion_atlas.sprites/fire_potion.tres",
            (Kind.Event, _) => "atlases/ui_atlas.sprites/map/icons/map_unknown.tres",
            (_, null) => "atlases/ui_atlas.sprites/top_bar/top_bar_deck.tres",
            _ when pool == CustomPool => "ui/rest_site/option_smith.png",
            (_, ColorlessCardPool) => "atlases/ui_atlas.sprites/card/energy_colorless.tres",
            _ => "packed/card_library/pool_filter_other.png"
        };
        return ResourceLoader.Load<Texture2D>("res://images/" + path)
            ?? throw new InvalidOperationException("Missing icon: " + path);
    }

    static bool Selectable(CardModel card) =>
        card.ShouldShowInCardLibrary && card.Rarity != CardRarity.Ancient;

    // Was trotz Blacklist noch vorkommen darf
    static string ActiveText(ICollection<string> blocked, string lineBreak = " · ")
    {
        var cards = Groups().Where(g => g.Kind == Kind.Card).SelectMany(g => g.Pool!.AllCards)
            .Where(Selectable).Count(c => !blocked.Contains(c.Id.Entry));
        var relics = Items.Relics().Concat(Ancients.Relics()).Count(r => !blocked.Contains(Items.Key(r)));
        var potions = Items.Potions().Count(p => !blocked.Contains(Items.Key(p)));
        var events = Events.All().Count(e => !blocked.Contains(Items.Key(e)));
        return T($"{cards} Karten · {relics} Relikte{lineBreak}{potions} Tränke · {events} Ereignisse",
            $"{cards} cards · {relics} relics{lineBreak}{potions} potions · {events} events");
    }

    // Dasselbe Popup wie beim Aufgeben eines Runs
    static async void Confirm(string title, string text, Action confirmed)
    {
        try
        {
            var modals = NModalContainer.Instance;
            if (modals == null || modals.OpenModal != null || NGenericPopup.Create() is not { } popup) return;
            modals.Add(popup);
            LocString Loc(string key) => new("main_menu_ui", key);
            var answer = popup.WaitForConfirmation(Loc("ABANDON_RUN_CONFIRMATION.body"),
                Loc("ABANDON_RUN_CONFIRMATION.header"), Loc("GENERIC_POPUP.cancel"), Loc("GENERIC_POPUP.confirm"));
            popup.GetNode<NVerticalPopup>("VerticalPopup").SetText(title, text);
            if (await answer) confirmed();
        }
        catch (Exception e) { GD.PrintErr("[CardBlacklist2] " + e); }
    }

    const int SectionGap = 22, HeaderHeight = 40;

    // Ein Raster mit Zwischenüberschrift, ausgeblendet, solange nichts darin zu sehen ist
    class Section
    {
        public readonly string Key;
        public readonly Kind Kind;
        public readonly VBoxContainer Box = new();
        public readonly Label? Header;
        public readonly GridContainer Grid;
        public readonly List<Tile> Tiles = new();

        public Section(Node parent, string key, string title, Kind kind)
        {
            (Key, Kind) = (key, kind);
            Box.AddThemeConstantOverride("separation", Tile.Gap);
            if (title != "")
            {
                Header = Style.Title(title);
                Header.AddThemeFontSizeOverride("font_size", 26);
                Header.CustomMinimumSize = new Vector2(0, HeaderHeight);
                Header.VerticalAlignment = VerticalAlignment.Center;
                Box.AddChild(Header);
            }
            Grid = new GridContainer();
            Grid.AddThemeConstantOverride("h_separation", Tile.Gap);
            Grid.AddThemeConstantOverride("v_separation", Tile.Gap);
            Box.AddChild(Grid);
            parent.AddChild(Box);
        }
    }

    const int SidebarWidth = 356, TopMargin = 18;

    public static void Editor()
    {
        var groups = Groups();
        var presets = Load();
        var selected = "";
        var blocked = new HashSet<string>();
        var rows = new List<Tile>();
        var presetButtons = new Dictionary<string, (Button Button, Label Name, Label Count)>();
        var anchor = -1; // zuletzt angeklickte Zeile, Startpunkt für Shift-Klick

        var presetList = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var selectAll = new Button();

        var ready = false; // Karten, die zu früh gezeichnet werden, bleiben leer
        var root = OpenFull();

        // Seitenleiste über die ganze Höhe: Suche, Filter, Presets, ganz unten der Zurück-Pfeil
        var back = new ColorRect { Color = new Color(0.04f, 0.06f, 0.07f), AnchorBottom = 1, OffsetRight = SidebarWidth };
        root.AddChild(back);
        var sidebar = new PanelContainer();
        sidebar.AddThemeStyleboxOverride("panel", Style.Sidebar());
        sidebar.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        back.AddChild(sidebar);
        var left = new VBoxContainer();
        left.AddThemeConstantOverride("separation", 10);
        sidebar.AddChild(left);
        var search = new LineEdit
        {
            PlaceholderText = T("Suchen (#Block: im Effekt)", "Search (#Block: in effects)"), ClearButtonEnabled = true,
            TooltipText = T("Sucht im Namen. Mit # vor dem Wort auch im Effekt, zum Beispiel #Block", "Searches names. Put # before a word to include effects, for example #Block")
        };
        left.AddChild(search);
        var filters = new HFlowContainer();
        foreach (var gap in new[] { "h_separation", "v_separation" }) filters.AddThemeConstantOverride(gap, 0);
        left.AddChild(filters);
        selectAll.Pressed += ToggleView;
        selectAll.AddThemeFontSizeOverride("font_size", 19);
        left.AddChild(selectAll);
        var hint = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(SidebarWidth - 36, 0),
            Text = T("Anklicken zum Sperren oder Freigeben, mit Shift von–bis", "Click to block or unblock, hold Shift to select a range")
        };
        hint.AddThemeFontSizeOverride("font_size", 16);
        hint.Modulate = new Color(1, 1, 1, 0.75f);
        left.AddChild(hint);
        left.AddChild(Style.Title("Presets"));
        var newRow = new HBoxContainer();
        left.AddChild(newRow);
        var input = new LineEdit { PlaceholderText = T("Neues Preset", "New preset"), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        newRow.AddChild(input);
        Btn(newRow, T("Neu", "Add"), Create);
        input.TextSubmitted += _ => Create();
        var presetScroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        left.AddChild(presetScroll);
        presetScroll.AddChild(presetList);
        left.AddChild(new Control { CustomMinimumSize = new Vector2(0, ArrowHeight), MouseFilter = Control.MouseFilterEnum.Ignore });

        // Das Raster füllt den ganzen Rest
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        scroll.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        scroll.OffsetLeft = SidebarWidth;
        root.AddChild(scroll);
        var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        foreach (var side in new[] { "margin_top", "margin_bottom" }) margin.AddThemeConstantOverride(side, TopMargin);
        scroll.AddChild(margin);
        var list = new VBoxContainer();
        list.AddThemeConstantOverride("separation", SectionGap);
        margin.AddChild(list);
        var sections = new List<Section>();

        if (groups.All(g => g.Name != _group)) _group = AllCards;
        AddFilters(filters, groups, () => Refresh());

        foreach (var (group, kind, pool) in groups)
        foreach (var item in ItemsOf(kind, pool))
        {
            // Alle Karten teilen sich ein Raster, damit "Alle Karten" keine Lücken zwischen den Charakteren hat
            var key = kind == Kind.Card ? "" : group + "\n" + item.Section;
            if (sections.Count == 0 || sections[^1].Key != key) sections.Add(new Section(list, key, item.Section, kind));
            var tile = new Tile(item, group);
            var index = rows.Count;
            tile.Button.Toggled += on => Clicked(index, on);
            sections[^1].Grid.AddChild(tile.Root);
            sections[^1].Tiles.Add(tile);
            rows.Add(tile);
        }
        search.TextChanged += _ => Refresh();

        EnsurePreset();
        Select(presets.Keys.First());
        BuildPresets();
        Refresh();
        AddBack(root);

        scroll.GetVScrollBar().ValueChanged += _ => UpdateCards();
        _onClose = () => { foreach (var row in rows) row.Show(false); };
        scroll.Resized += Arrange;
        // Erst zeichnen, wenn das Fenster wirklich im Spiel hängt
        Callable.From(() => { ready = true; Arrange(); }).CallDeferred();

        Kind ViewKind() => groups.FirstOrDefault(g => g.Name == _group).Kind; // AllCards ergibt Kind.Card

        // So viele Spalten, wie in die Breite passen
        void Arrange()
        {
            if (!ready || !GodotObject.IsInstanceValid(scroll) || !scroll.IsInsideTree()) return;
            var room = scroll.Size.X - 16; // Platz für den Rollbalken
            int Fit(float width, Kind kind) => Math.Max(1, (int)((width + Tile.Gap) / (Tile.Size(kind).X + Tile.Gap)));
            var used = Fit(room, Kind.Card) * (Tile.Size(Kind.Card).X + Tile.Gap) - Tile.Gap;
            foreach (var section in sections) section.Grid.Columns = Fit(used, section.Kind);
            margin.AddThemeConstantOverride("margin_left", Math.Max(0, (int)((room - used) / 2)));
            UpdateCards();
        }

        // Nur Karten im sichtbaren Bereich (plus eine Reihe Rand) zeichnen
        void UpdateCards()
        {
            if (!ready || !GodotObject.IsInstanceValid(scroll) || !scroll.IsInsideTree()) return;
            var show = new List<Tile>();
            var start = (float)TopMargin; // Oberkante des Abschnitts
            foreach (var section in sections)
            {
                var height = Tile.Size(section.Kind).Y + Tile.Gap;
                var top = scroll.ScrollVertical - height;
                var bottom = scroll.ScrollVertical + scroll.Size.Y + height;
                var position = 0;
                if (section.Header != null) start += section.Box.Visible ? HeaderHeight + Tile.Gap : 0;
                foreach (var row in section.Tiles)
                {
                    var y = start + position / section.Grid.Columns * height;
                    if (row.Root.Visible) position++;
                    if (row.Root.Visible && y + height > top && y < bottom) show.Add(row);
                    else row.Show(false);
                }
                if (position > 0) start += (position + section.Grid.Columns - 1) / section.Grid.Columns * height - Tile.Gap + SectionGap;
            }
            foreach (var row in show) row.Show(true);
        }

        // Ohne Preset gäbe es nichts zum Ankreuzen, daher immer eines bereitstellen
        void EnsurePreset()
        {
            if (presets.Count > 0) return;
            presets[T("Standard", "Default")] = new();
            Save(presets);
        }

        void Create()
        {
            var name = input.Text.Trim();
            if (name == "") return;
            if (presets.TryAdd(name, new())) Save(presets);
            input.Clear();
            Select(name);
            BuildPresets();
        }

        void Delete(string name)
        {
            presets.Remove(name);
            presetButtons.Remove(name); // sonst sucht UpdateTexts noch nach dem gelöschten Preset
            Save(presets);
            EnsurePreset();
            if (name == selected) Select(presets.Keys.First());
            BuildPresets();
        }

        // Lädt die gespeicherte Auswahl eines Presets in die Kartenliste
        void Select(string name)
        {
            selected = name;
            blocked = presets[name];
            anchor = -1;
            foreach (var row in rows) row.SetBlocked(blocked.Contains(row.Id));
            UpdateTexts();
        }

        void BuildPresets()
        {
            foreach (var child in presetList.GetChildren().OfType<Control>())
            {
                child.Hide();
                child.QueueFree();
            }
            presetButtons.Clear();
            var presetGroup = new ButtonGroup();
            foreach (var name in presets.Keys)
            {
                // Pass, damit die Zeile auch über ihren Knöpfen als "Maus darüber" gilt
                var row = new Control { CustomMinimumSize = new Vector2(0, 86), MouseFilter = Control.MouseFilterEnum.Pass };
                presetList.AddChild(row);
                var button = Btn(row, "", () => Select(name));
                // Mit Abständen: hängt die Zeile schon im Fenster, behielte der Knopf sonst seine kleine Anfangsgröße
                button.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
                button.MouseFilter = Control.MouseFilterEnum.Pass;
                button.FocusMode = Control.FocusModeEnum.None;
                button.ToggleMode = true;
                button.ButtonGroup = presetGroup;
                button.ButtonPressed = name == selected;

                Label Line(float top, float height, int fontSize)
                {
                    var label = new Label
                    {
                        MouseFilter = Control.MouseFilterEnum.Ignore,
                        VerticalAlignment = VerticalAlignment.Center,
                        ClipText = true,
                        AnchorRight = 1, OffsetLeft = 14, OffsetRight = -8, OffsetTop = top, OffsetBottom = top + height
                    };
                    label.AddThemeFontSizeOverride("font_size", fontSize);
                    button.AddChild(label);
                    return label;
                }
                var title = Line(5, 32, 24);
                title.Text = name;
                presetButtons[name] = (button, title, Line(36, 44, 15));

                // Papierkorb, nur sichtbar, solange die Maus über der Zeile ist
                var remove = Style.Trash();
                remove.Pressed += () => Confirm(T("Preset löschen?", "Delete preset?"),
                    $"[gold]{name.Replace("[", "[lb]")}[/gold] " + T("wird gelöscht.\n\nDas kann nicht rückgängig gemacht werden.",
                        "will be deleted.\n\nThis cannot be undone."),
                    () => Delete(name));
                row.AddChild(remove);
                remove.AnchorLeft = remove.AnchorRight = 1;
                (remove.OffsetLeft, remove.OffsetRight, remove.OffsetTop, remove.OffsetBottom) = (-58, -8, 18, 68);
                remove.MouseFilter = Control.MouseFilterEnum.Pass;
                remove.TooltipText = T("Preset löschen", "Delete preset");
                remove.Modulate = Colors.Transparent;
                row.MouseEntered += () => remove.Modulate = Colors.White;
                row.MouseExited += () => remove.Modulate = Colors.Transparent;
            }
            UpdateTexts();
        }

        void Set(int index, bool on)
        {
            var row = rows[index];
            row.SetBlocked(on);
            if (on) blocked.Add(row.Id); else blocked.Remove(row.Id);
        }

        // Sichtbare, sperrbare Zeilen
        List<int> View() => Enumerable.Range(0, rows.Count)
            .Where(i => rows[i].Root.Visible && !rows[i].Button.Disabled).ToList();

        void Clicked(int index, bool on)
        {
            var range = anchor >= 0 && rows[anchor].Root.Visible && Input.IsKeyPressed(Key.Shift)
                ? View().Where(i => i >= Math.Min(anchor, index) && i <= Math.Max(anchor, index)).ToList()
                : new List<int> { index };
            foreach (var i in range) Set(i, on);
            anchor = index;
            Save(presets);
            UpdateTexts();
        }

        bool AllSelected(List<int> view) => view.Count > 0 && view.All(i => blocked.Contains(rows[i].Id));

        void ToggleView()
        {
            var view = View();
            var on = !AllSelected(view);
            foreach (var i in view) Set(i, on);
            Save(presets);
            UpdateTexts();
        }

        void UpdateTexts()
        {
            var view = View();
            var noun = ViewKind() switch
            {
                Kind.Relic => T("Relikte", "relics"), Kind.Potion => T("Tränke", "potions"),
                Kind.Event => T("Ereignisse", "events"), Kind.Ancient => T("Belohnungen", "Ancient rewards"), _ => T("Karten", "cards")
            };
            selectAll.Text = AllSelected(view)
                ? T($"Alle {view.Count} {noun} freigeben", $"Unblock all {view.Count} {noun}")
                : T($"Alle {view.Count} {noun} sperren", $"Block all {view.Count} {noun}");
            selectAll.Disabled = view.Count == 0;
            foreach (var (name, entry) in presetButtons)
            {
                entry.Count.Text = ActiveText(presets[name], "\n");
                entry.Name.AddThemeColorOverride("font_color", name == selected ? StsColors.gold : StsColors.cream);
            }
        }

        void Refresh()
        {
            var text = search.Text;
            foreach (var row in rows)
                row.Root.Visible = (row.Group == _group || _group == AllCards && row.Item.Kind == Kind.Card)
                    && row.Item.Matches(text);
            foreach (var section in sections) section.Box.Visible = section.Tiles.Any(t => t.Root.Visible);
            scroll.ScrollVertical = 0;
            UpdateCards();
            UpdateTexts();
        }
    }

    // Eigener Menüeintrag vor "Quit". Muss vor _Ready laufen, damit das Spiel
    // ihn wie seine eigenen Einträge behandelt (Markierung beim Darüberfahren).
    [HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
    static class MenuPatch
    {
        const string Text = "Card Blacklist";

        static void Prefix(NMainMenu __instance)
        {
            try
            {
                var quit = __instance.GetNode<NMainMenuTextButton>("MainMenuTextButtons/QuitButton");
                var menu = quit.GetParent();
                var entry = (NMainMenuTextButton)quit.Duplicate(
                    (int)(Node.DuplicateFlags.Groups | Node.DuplicateFlags.Scripts | Node.DuplicateFlags.UseInstantiation));
                entry.Name = "CardBlacklistButton";
                menu.AddChild(entry);
                menu.MoveChild(entry, quit.GetIndex());

                var label = entry.label!;
                label.Resized += () => label.PivotOffset = label.Size * 0.5f;
                label.Text = Text;
                label.ApplyLocaleFontSubstitution(FontType.Regular, ThemeConstants.Label.Font);
                entry.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => Editor()));
            }
            catch (Exception e)
            {
                // Falls ein Spielupdate das Menü ändert: einfacher Knopf oben links
                GD.PrintErr("[CardBlacklist2] " + e);
                Btn(__instance, Text, Editor).Position = new Vector2(40, 40);
            }
        }
    }
}
