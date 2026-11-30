using FieldProbe.App.Services;
using FieldProbe.Core;

namespace FieldProbe.App.ViewModels;

// Variáveis criadas pelo usuário na árvore (botão "+").

public sealed partial class MainViewModel
{
    // ===================== Variáveis do usuário (botão "+" na árvore) =====================

    private static TagNodeViewModel? FindParent(TagNodeViewModel target)
    {
        TagNodeViewModel? Search(IEnumerable<TagNodeViewModel> nodes)
        {
            foreach (var node in nodes)
            {
                if (node.Children.Contains(target)) return node;
                if (Search(node.Children) is { } found) return found;
            }
            return null;
        }
        return Search(target.Connection.Nodes);
    }

    private static CustomTag ToTag(TagNodeViewModel node) =>
        new(node.Node.Key ?? string.Empty, node.Name, node.Node.Address!.Address, node.Node.Address.DataType, node.Node.Address.ByteOrder, node.Node.Address.Length);

    private async Task AddVariableAsync()
    {
        // Clicou na conexão: endereço livre, a pasta sai do próprio endereço (cria o DB na árvore se faltar)
        if (SelectedTreeItem is ConnectionViewModel { SupportsFreeVariables: true } target)
        {
            await AddFreeVariableAsync(target);
            return;
        }

        if (SelectedTreeItem is not TagNodeViewModel selected) return;
        var folder = selected.IsCustom ? FindParent(selected) : selected;
        if (folder is not { CanAddVariable: true }) return;

        var connection = folder.Connection;
        var tags = CustomTags.Load(connection.Settings);
        var key = folder.Node.CustomFolder!;
        var tag = DialogService.EditVariable(connection, key, folder.Name, null, folder.Node.AddressHint ?? string.Empty,
            name => tags.Any(t => t.Folder == key && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)));
        if (tag is null) return;

        tags.Add(tag);
        CustomTags.Save(connection.Settings, tags);
        IsDirty = true;

        // Insere depois das outras variáveis do usuário (antes dos endereços automáticos, no Modbus)
        var index = folder.Children.Count(c => c.IsCustom);
        var node = CustomTags.ToNode(tag);
        folder.Node.Children.Insert(index, node);
        var item = new TagNodeViewModel(node, connection);
        folder.Children.Insert(index, item);
        folder.IsExpanded = true;
        SelectedTreeItem = item;
        AddLog(connection.Name, "INFO", $"Variável criada: {tag.Name} = {tag.Summary}");
    }

    private async Task AddFreeVariableAsync(ConnectionViewModel connection)
    {
        var tags = CustomTags.Load(connection.Settings);
        var tag = DialogService.EditVariable(connection, string.Empty, connection.Name, null, string.Empty,
            name => tags.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)));
        if (tag is null) return;

        tags.Add(tag);
        CustomTags.Save(connection.Settings, tags);

        // DB que ainda não aparece na árvore: entra na lista de DBs da conexão
        if (tag.Folder.StartsWith("DB", StringComparison.OrdinalIgnoreCase) && int.TryParse(tag.Folder[2..], out var db))
        {
            var list = connection.Settings.Options.TryGetValue("DbList", out var text) ? text : string.Empty;
            var numbers = list.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => int.TryParse(x, out var n) ? n : -1).Where(n => n > 0).ToList();
            if (!numbers.Contains(db))
            {
                numbers.Add(db);
                connection.Settings.Options["DbList"] = string.Join(", ", numbers.OrderBy(n => n));
            }
        }

        IsDirty = true;
        await connection.RefreshAsync();

        // Abre a pasta e seleciona a variável nova
        foreach (var folder in connection.Nodes.Where(n => string.Equals(n.Node.CustomFolder, tag.Folder, StringComparison.OrdinalIgnoreCase)))
        {
            folder.IsExpanded = true;
            SelectedTreeItem = folder.Children.FirstOrDefault(c => c.IsCustom && c.Name == tag.Name) ?? (object)folder;
        }
        AddLog(connection.Name, "INFO", $"Variável criada: {tag.Name} = {tag.Summary} (pasta {tag.Folder})");
    }

    /// <summary>Chave da pasta (ex.: "DB37"), para pastas que não são variáveis.</summary>
    private static string? FolderKey(TagNodeViewModel node) =>
        node.IsVariable || node.IsPlaceholder ? null : node.Node.CustomFolder ?? node.Node.Key;

    private async Task RemoveFolderAsync()
    {
        if (SelectedTreeItem is not TagNodeViewModel folder || FolderKey(folder) is not { } key ||
            folder.Connection.Driver is not IRemovableFolders removable) return;

        var connection = folder.Connection;
        var variables = CustomTags.Load(connection.Settings).Count(t => string.Equals(t.Folder, key, StringComparison.OrdinalIgnoreCase));
        var message = $"Tirar o {key} da árvore de {connection.Name}?" +
                      (variables > 0 ? $"\n\nAs {variables} variável(is) criadas nele também serão removidas." : string.Empty) +
                      "\n\nNada é apagado no CLP: só deixa de aparecer aqui. Itens já monitorados continuam na lista.";
        if (!DialogService.Confirm(message)) return;

        removable.RemoveFolder(connection.Settings, key);
        IsDirty = true;
        await connection.RefreshAsync();
        SelectedTreeItem = connection;
        AddLog(connection.Name, "INFO", $"{key} removido da árvore");
    }

    private void EditVariable()
    {
        if (SelectedTreeItem is not TagNodeViewModel { IsCustom: true } selected || FindParent(selected) is not { } folder) return;

        var connection = selected.Connection;
        var tags = CustomTags.Load(connection.Settings);
        var old = ToTag(selected);
        var position = tags.FindIndex(t => t.Folder == old.Folder && t.Name == old.Name && t.Address == old.Address);
        var tag = DialogService.EditVariable(connection, old.Folder, folder.Name, old, old.Address,
            name => tags.Any(t => t.Folder == old.Folder && !string.Equals(t.Name, old.Name, StringComparison.OrdinalIgnoreCase)
                                  && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)));
        if (tag is null) return;

        if (position >= 0) tags[position] = tag; else tags.Add(tag);
        CustomTags.Save(connection.Settings, tags);
        IsDirty = true;

        var index = folder.Children.IndexOf(selected);
        var node = CustomTags.ToNode(tag);
        folder.Node.Children[folder.Node.Children.IndexOf(selected.Node)] = node;
        var item = new TagNodeViewModel(node, connection);
        folder.Children[index] = item;
        SelectedTreeItem = item;
        AddLog(connection.Name, "INFO", $"Variável editada: {tag.Name} = {tag.Summary}");
    }

    private void RemoveVariable()
    {
        if (SelectedTreeItem is not TagNodeViewModel { IsCustom: true } selected || FindParent(selected) is not { } folder) return;
        if (!DialogService.Confirm($"Remover a variável '{selected.Name}' da árvore?\n(Itens já monitorados continuam na lista.)")) return;

        var connection = selected.Connection;
        var old = ToTag(selected);
        var tags = CustomTags.Load(connection.Settings);
        tags.RemoveAll(t => t.Folder == old.Folder && t.Name == old.Name && t.Address == old.Address);
        CustomTags.Save(connection.Settings, tags);
        IsDirty = true;

        folder.Node.Children.Remove(selected.Node);
        folder.Children.Remove(selected);
        SelectedTreeItem = folder;
        AddLog(connection.Name, "INFO", $"Variável removida: {old.Name}");
    }
}
