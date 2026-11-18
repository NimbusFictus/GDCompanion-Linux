using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private Dictionary<string, DataGrid> TableGrids => new() { ["items"] = ItemGrid, ["blueprints"] = BlueprintGrid };
    private bool _tableLayoutsHooked;

    /// <summary>Puts the saved column order and widths back and starts watching the grids for changes.</summary>
    private void RestoreTableLayouts()
    {
        foreach (var (key, grid) in TableGrids)
        {
            if (grid is null) continue;
            if (_settings.TableLayouts.TryGetValue(key, out var saved))
            {
                foreach (var layout in saved.OrderBy(x => x.Index))
                {
                    var column = grid.Columns.FirstOrDefault(c => c.Header?.ToString() == layout.Header);
                    if (column is null) continue;
                    if (layout.Width >= 30 && layout.Width < 4000) column.Width = new DataGridLength(layout.Width);
                    if (layout.Index >= 0 && layout.Index < grid.Columns.Count) column.DisplayIndex = layout.Index;
                }
            }
            if (_tableLayoutsHooked) continue;
            grid.ColumnReordered += (_, _) => _ = SaveTableLayoutsAsync();
            // widths change while the header border is dragged; saving when the mouse button is released catches it
            grid.AddHandler(InputElement.PointerReleasedEvent, (_, _) => _ = SaveTableLayoutsAsync(), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        }
        _tableLayoutsHooked = true;
    }

    private async Task SaveTableLayoutsAsync()
    {
        if (!_settingsLoaded) return;
        var changed = false;
        foreach (var (key, grid) in TableGrids)
        {
            if (grid is null || grid.Columns.Count == 0) continue;
            var current = grid.Columns.Select(c => new ColumnLayout(c.Header?.ToString() ?? "", c.DisplayIndex, Math.Round(c.ActualWidth))).ToList();
            if (current.Any(c => c.Width <= 0)) continue;   // grid not shown yet: no real widths to keep
            if (_settings.TableLayouts.TryGetValue(key, out var old) && old.SequenceEqual(current)) continue;
            _settings.TableLayouts[key] = current; changed = true;
        }
        if (!changed) return;
        try { await _settings.SaveAsync(); } catch (IOException) { }
    }

    private async void ResetTableLayouts(object sender, RoutedEventArgs e)
    {
        _settings.TableLayouts.Clear();
        try { await _settings.SaveAsync(); } catch (IOException) { }
        SetStatus("Table layouts reset", "The columns are back to the default order and width after you restart GDCompanion.", 100);
    }
}
