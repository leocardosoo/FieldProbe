using FieldProbe.App.Localization;
using System.Collections.ObjectModel;
using FieldProbe.App.Mvvm;
using FieldProbe.Core;

namespace FieldProbe.App.ViewModels;

/// <summary>Tree node, with on-demand loading of children (OPC UA, Logix program tags...).</summary>
public sealed class TagNodeViewModel : ObservableObject
{
    private bool _isExpanded;
    private bool _loaded;

    public TagNodeViewModel(TagNode node, ConnectionViewModel connection)
    {
        Node = node;
        Connection = connection;

        foreach (var child in node.Children)
            Children.Add(new TagNodeViewModel(child, connection));

        if (node.HasLazyChildren && node.Children.Count == 0)
            Children.Add(Placeholder(connection, Loc.T("Tree.Loading")));
        else
            _loaded = true;
    }

    private TagNodeViewModel(string text, ConnectionViewModel connection)
    {
        Node = new TagNode(text);
        Connection = connection;
        IsPlaceholder = true;
        _loaded = true;
    }

    public TagNode Node { get; }

    public ConnectionViewModel Connection { get; }

    public bool IsPlaceholder { get; }

    public string Name => Node.Name;

    public string? ToolTip => Node.Description ?? Node.Address?.Address;

    public bool IsVariable => Node.Address is not null;

    /// <summary>Folder where the user can create variables (S7 DB, Modbus area): shows the "+" button.</summary>
    public bool CanAddVariable => !IsPlaceholder && Node.CustomFolder is not null;

    /// <summary>Variable created by the user (can be edited or removed).</summary>
    public bool IsCustom => Node.IsCustom;

    public string? Subtitle => Node.Subtitle;

    public bool HasSubtitle => !string.IsNullOrEmpty(Node.Subtitle);

    /// <summary>Segoe MDL2 glyph: folder, variable or information.</summary>
    public string Glyph => IsPlaceholder ? "" : IsVariable ? "" : "";

    public ObservableCollection<TagNodeViewModel> Children { get; } = new();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!Set(ref _isExpanded, value)) return;
            if (value && !_loaded) _ = LoadChildrenAsync();
        }
    }

    private async Task LoadChildrenAsync()
    {
        _loaded = true;
        try
        {
            var children = await Connection.Driver.BrowseAsync(Node);
            Children.Clear();
            foreach (var child in children)
                Children.Add(new TagNodeViewModel(child, Connection));
            if (Children.Count == 0)
                Children.Add(Placeholder(Connection, Loc.T("Tree.Empty")));
        }
        catch (Exception ex)
        {
            Children.Clear();
            Children.Add(Placeholder(Connection, Loc.F("Tree.BrowseError", ErrorText.Of(ex))));
            _loaded = false; // allows retrying when expanding again
        }
    }

    private static TagNodeViewModel Placeholder(ConnectionViewModel connection, string text) => new(text, connection);

    /// <summary>Informational-only node (errors, warnings).</summary>
    public static TagNodeViewModel Message(ConnectionViewModel connection, string text) => new(text, connection);
}
