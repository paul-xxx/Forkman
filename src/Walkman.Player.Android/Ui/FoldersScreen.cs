using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Widget;
using Walkman.Player.Droid.Core;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// «Папки в библиотеке»: дерево всех папок, где нашлась музыка, с переключателями.
/// Выключенная папка скрывает и всё внутри неё (рингтоны, звуки игр, записи мессенджеров…).
/// Промежуточные папки без музыки и с одной вложенной схлопываются в одну строку.
/// Файлы не удаляются — просто не показываются во вкладках библиотеки.
/// </summary>
public sealed class FoldersScreen : PageScreen
{
    private sealed class Node
    {
        public string Path = "";
        public string Name = "";
        public int Own;
        public int Total;
        public Node? Parent;
        public readonly List<Node> Children = new();
    }

    private readonly LinearLayout _list;
    private readonly TextView _summary;
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private List<(string Title, List<Node> Roots)> _sections = new();

    /// <summary>Видимость поменялась — библиотеку надо перерисовать.</summary>
    public event Action? Changed;

    public FoldersScreen(Activity host) : base(host, Tr.S(Resource.String.folders_title))
    {
        var intro = Skin.CardText(Tr.S(Resource.String.folders_intro));
        intro.SetPadding(Skin.Dp(4), Skin.Dp(4), Skin.Dp(4), 0);
        Cards.AddView(intro);

        var actions = Skin.Row2();
        _summary = Skin.Label("", 12.5f, Skin.Accent);
        actions.AddView(_summary, Skin.Lp(0, -2, 1f));
        var showAll = Skin.Pill(Tr.S(Resource.String.show_all), () =>
        {
            Hub.ShowAllFolders();
            Rebuild();
            Changed?.Invoke();
        });
        ((LinearLayout.LayoutParams)showAll.LayoutParameters!).RightMargin = 0;
        actions.AddView(showAll);
        var actionsLp = Top(12);
        actionsLp.SetMargins(Skin.Dp(4), Skin.Dp(12), 0, Skin.Dp(4));
        Cards.AddView(actions, actionsLp);

        _list = Skin.Column();
        Cards.AddView(_list, Top(8));
    }

    protected override void OnShowing()
    {
        _sections = BuildTree(Hub.Library);
        Rebuild();
    }

    // ── дерево ──────────────────────────────────────────────────────────────────
    private static (string Root, string Title) StorageRoot(string folder)
    {
        const string phone = "/storage/emulated/0";
        if (folder.StartsWith(phone, StringComparison.OrdinalIgnoreCase)) return (phone, Tr.S(Resource.String.storage_phone));
        if (folder.StartsWith("/storage/", StringComparison.OrdinalIgnoreCase))
        {
            int slash = folder.IndexOf('/', "/storage/".Length);
            string root = slash < 0 ? folder : folder[..slash];
            return (root, Tr.S(Resource.String.storage_card));
        }
        return ("", Tr.S(Resource.String.storage_added));
    }

    private static List<(string, List<Node>)> BuildTree(IEnumerable<LibraryTrack> tracks)
    {
        var counts = tracks.GroupBy(t => string.IsNullOrEmpty(t.Folder) ? "" : t.Folder.TrimEnd('/'),
                                    StringComparer.OrdinalIgnoreCase)
                           .Where(g => g.Key.Length > 0)
                           .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var sections = new Dictionary<string, (string Title, Dictionary<string, Node> Nodes, List<Node> Roots)>();
        foreach (var (folder, count) in counts)
        {
            var (root, title) = StorageRoot(folder);
            if (!sections.TryGetValue(root, out var section))
            {
                section = (title, new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase), new List<Node>());
                sections[root] = section;
            }
            string relative = root.Length > 0 ? folder[root.Length..].TrimStart('/') : folder;
            if (relative.Length == 0)
            {
                // музыка прямо в корне памяти
                if (!section.Nodes.TryGetValue(folder, out var rootNode))
                {
                    rootNode = new Node { Path = folder, Name = Tr.S(Resource.String.storage_root) };
                    section.Nodes[folder] = rootNode;
                    section.Roots.Add(rootNode);
                }
                rootNode.Own += count;
                continue;
            }
            var parts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            Node? parent = null;
            string path = root;
            foreach (var part in parts)
            {
                path = path.Length == 0 ? part : path + "/" + part;
                if (!section.Nodes.TryGetValue(path, out var node))
                {
                    node = new Node { Path = path, Name = part, Parent = parent };
                    section.Nodes[path] = node;
                    if (parent is null) section.Roots.Add(node);
                    else parent.Children.Add(node);
                }
                parent = node;
            }
            if (parent is not null) parent.Own += count;
        }

        var result = new List<(string, List<Node>)>();
        foreach (var (_, (title, _, roots)) in sections.OrderBy(s => s.Key.Length == 0 ? 2 : s.Key.Contains("emulated") ? 0 : 1))
        {
            foreach (var r in roots) { Total(r); Compress(r, top: true); }
            Sort(roots);
            result.Add((title, roots));
        }
        return result;
    }

    private static int Total(Node n)
    {
        n.Total = n.Own + n.Children.Sum(Total);
        return n.Total;
    }

    /// <summary>Цепочка «папка без музыки → одна вложенная» сливается в строку «a/b/c».</summary>
    private static void Compress(Node n, bool top)
    {
        if (!top)
        {
            while (n.Own == 0 && n.Children.Count == 1)
            {
                var only = n.Children[0];
                n.Name = n.Name + "/" + only.Name;
                n.Path = only.Path;
                n.Own = only.Own;
                n.Children.Clear();
                foreach (var c in only.Children) { c.Parent = n; n.Children.Add(c); }
            }
        }
        foreach (var c in n.Children) Compress(c, top: false);
    }

    private static void Sort(List<Node> nodes)
    {
        nodes.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        foreach (var n in nodes) Sort(n.Children);
    }

    // ── строки ──────────────────────────────────────────────────────────────────
    private void Rebuild()
    {
        _list.RemoveAllViews();
        int hiddenTracks = Hub.Library.Count(t => !Hub.IsVisible(t));
        _summary.Text = hiddenTracks == 0
            ? Tr.S(Resource.String.folders_all_shown)
            : Tr.F(Resource.String.folders_hidden_tracks, Tr.Tracks(hiddenTracks));

        if (_sections.Count == 0)
        {
            _list.AddView(Skin.CardText(Tr.S(Resource.String.folders_none)));
            return;
        }
        foreach (var (title, roots) in _sections)
        {
            if (_sections.Count > 1) _list.AddView(Skin.Section(title.ToUpperInvariant()));
            var card = Skin.Card();
            card.SetPadding(0, Skin.Dp(6), 0, Skin.Dp(6));
            foreach (var root in roots) AddRows(card, root, 0);
            _list.AddView(card);
        }
    }

    private void AddRows(LinearLayout card, Node node, int depth)
    {
        bool parentHidden = node.Parent is not null && Hub.IsFolderHidden(node.Parent.Path);
        bool hidden = Hub.IsFolderHidden(node.Path);
        bool expanded = _expanded.Contains(node.Path);

        var row = Skin.Row2();
        row.SetPadding(Skin.Dp(8 + depth * 18), 0, Skin.Dp(14), 0);
        row.SetMinimumHeight(Skin.Dp(56));
        row.Background = Skin.Pressable(null, new Android.Graphics.Drawables.ColorDrawable(new Color(unchecked((int)0x0FFFFFFF))));

        var chevron = new IconView(Host, Icon.Chevron, node.Children.Count > 0 ? unchecked((int)0x99FFFFFF) : 0)
        {
            Rotation = expanded ? 90f : 0f
        };
        row.AddView(chevron, Skin.Lp(Skin.Dp(28), Skin.Dp(28)));

        var text = Skin.Column();
        var name = Skin.Label(node.Name, 14, Skin.Text);
        name.SetSingleLine(true);
        name.Ellipsize = TextUtils.TruncateAt.Middle;
        text.AddView(name);
        string sub = Tr.Tracks(node.Total);
        if (node.Children.Count > 0 && node.Own > 0) sub += " · " + Tr.F(Resource.String.folders_here, node.Own);
        var subtitle = Skin.Label(sub, 11.5f, unchecked((int)0x80FFFFFF));
        subtitle.SetPadding(0, Skin.Dp(2), 0, 0);
        text.AddView(subtitle);
        var textLp = Skin.Lp(0, -2, 1f);
        textLp.SetMargins(Skin.Dp(4), Skin.Dp(8), Skin.Dp(10), Skin.Dp(8));
        row.AddView(text, textLp);

        var toggle = new ToggleSwitch(Host, !hidden);
        toggle.Enabled = !parentHidden;
        toggle.Toggled += on =>
        {
            Hub.SetFolderHidden(node.Path, !on);
            // перерисовка после анимации переключателя
            toggle.PostDelayed(Rebuild, 230);
            Changed?.Invoke();
        };
        row.AddView(toggle);

        if (parentHidden || hidden) text.Alpha = 0.45f;
        if (parentHidden) toggle.Alpha = 0.35f;

        if (node.Children.Count > 0)
        {
            row.Clickable = true;
            row.Click += (_, _) =>
            {
                if (!_expanded.Remove(node.Path)) _expanded.Add(node.Path);
                Rebuild();
            };
        }
        card.AddView(row, Skin.Lp(-1, -2));

        if (expanded)
            foreach (var child in node.Children) AddRows(card, child, depth + 1);
    }
}
