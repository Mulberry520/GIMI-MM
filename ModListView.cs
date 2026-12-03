using System.Collections;
using System.Windows.Controls;

namespace ModManager;

public sealed class ModListView : ListView
{
    internal void ReplaceSelection(IEnumerable rows) => SetSelectedItems(rows);
}
