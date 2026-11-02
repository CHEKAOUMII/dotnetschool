# UI-rendering causes and fixes

Read this when data loads quickly but the page still takes a long time to appear or scroll, or when the user has lots of rows, a deep layout, or many images.

## Contents
1. Virtualization (the most common UI cause)
2. Filling collections
3. Visual tree size and layout cost
4. Bindings, converters, and templates
5. Images
6. Effects and animations
7. Page and window creation cost
8. Inspecting the UI

## 1. Virtualization

WPF creates a visual element for every item unless the panel virtualizes. For a grid of 2,000 students that can mean tens of thousands of elements and several seconds of layout.

Virtualization silently turns off when:
- The list or grid is inside a `ScrollViewer`, or in a `StackPanel` or `Grid` row with `Height="Auto"`. Give the control a bounded height (a `Grid` row with `*`) and let it scroll itself.
- `ScrollViewer.CanContentScroll="False"` is set.
- Grouping is on without `VirtualizingPanel.IsVirtualizingWhenGrouping="True"` (.NET 4.5+).
- The `ItemsPanel` is a plain `StackPanel` instead of `VirtualizingStackPanel`.

Recommended settings:

```xml
<DataGrid ItemsSource="{Binding Students}"
          EnableRowVirtualization="True"
          EnableColumnVirtualization="True"
          VirtualizingPanel.IsVirtualizing="True"
          VirtualizingPanel.VirtualizationMode="Recycling"
          VirtualizingPanel.IsVirtualizingWhenGrouping="True"
          ScrollViewer.CanContentScroll="True"
          AutoGenerateColumns="False" />
```

DataGrid specifics:
- Avoid `Width="Auto"` or `SizeToCells` on many columns; measuring every cell is expensive. Use fixed or star widths.
- Avoid `DataGridTemplateColumn` with heavy templates (nested grids, images) when a plain text column will do.
- `AutoGenerateColumns="True"` with reflection is slower than declared columns.
- For huge tables, load pages of rows (paging or "load more on scroll") instead of relying on virtualization alone.

## 2. Filling collections

- Assigning a prebuilt collection once (`Students = new ObservableCollection<T>(list)`) raises one change notification. Adding items one by one in a loop raises one per item and re-layouts each time.
- If the collection must be updated in place, use a collection type with `AddRange` / `ReplaceAll` that raises a single reset notification.
- Do not mutate a bound collection from a background thread; build it off-thread and assign on the UI thread.
- For huge lists, consider incremental loading, so the first screenful appears immediately.

## 3. Visual tree size and layout cost

- Deeply nested `Grid`/`StackPanel` layouts multiply measure and arrange passes. Flatten with one `Grid` and `Grid.Row`/`Grid.Column`, or use `UniformGrid` or `DockPanel` where suitable.
- `Grid` with many `Auto` rows is costlier than fixed or star rows.
- `TabControl` creates all tab contents up front when they are defined in XAML. Defer heavy tabs: load the content when the tab is first selected (bind `Content` to a ViewModel with a DataTemplate, or use `Loaded` plus a lazy flag).
- Collapsed elements (`Visibility="Collapsed"`) still exist in the tree and still get created. Hidden heavy content should be created on demand.
- `ItemsControl` inside `ItemsControl` inside `ItemsControl` (for example class → student → subject grades) is an expensive pattern. Flatten the data or use a grid.
- A `UserControl` repeated hundreds of times in a list is far heavier than a lean `DataTemplate`.

## 4. Bindings, converters, and templates

- Check the Visual Studio **Output** window for `System.Windows.Data Error` lines. Every failed binding costs time and floods the log. Fix them all.
- Do not put database calls, file access, or non-trivial computation in a property getter, converter, or `MultiValueConverter`; they are called repeatedly during layout. Compute once in the ViewModel.
- Prefer one-time bindings (`Mode=OneTime`) for static display fields in large lists.
- Avoid `RelativeSource FindAncestor` and `ElementName` bindings inside every row of a big list when a simpler binding works.
- `UpdateSourceTrigger=PropertyChanged` on a search box filtering a large collection will refilter on every keystroke; debounce.
- Frequent `PropertyChanged` for many properties during load (for example raising `OnPropertyChanged("")` repeatedly) triggers repeated updates. Raise only what changed, and once.
- `CollectionView` filtering and sorting of a large list on the UI thread can be slow; do it in the query where possible.

## 5. Images

- Student photos or logos loaded at full resolution are a very common hidden cost. Decode at display size:

```csharp
var bmp = new BitmapImage();
bmp.BeginInit();
bmp.DecodePixelWidth = 80;                  // roughly the displayed width
bmp.CacheOption = BitmapCacheOption.OnLoad; // release the file/stream afterwards
bmp.StreamSource = stream;
bmp.EndInit();
bmp.Freeze();                               // lets it be created off the UI thread
```

- Load images lazily (when the row becomes visible) or on a background thread, and show a placeholder.
- Store small thumbnails in the database for list views; keep the full photo for the detail page.
- Do not decode the same image repeatedly; cache it.

## 6. Effects and animations

- `DropShadowEffect` and `BlurEffect` are software-rendered in many scenarios and are costly when applied to many items. Use a simple border or a cheaper pre-rendered shadow.
- Remove or shorten animations that run while the page loads; they compete with layout.
- Large `Opacity` masks and `VisualBrush` backgrounds on big areas are expensive. Prefer solid or gradient brushes.
- If effects are unavoidable on static content, `RenderOptions.CachingHint` with `CacheMode` can help.

## 7. Page and window creation cost

- Big merged resource dictionaries re-parsed on every page creation slow each navigation. Merge dictionaries once at the application level (`App.xaml`) rather than in every window or page.
- `Frame` navigation creates a new `Page` each time unless `KeepAlive` is set. Cache pages for pages that are expensive to build and rarely change, and provide a refresh path.
- Creating a new heavy window per click (instead of reusing one) repeats all the XAML parsing and resource loading.
- Heavy work in a view's constructor delays the first frame; move it to `Loaded` and make it async.
- Use `x:Shared="False"` only where truly required; it creates a new instance for each use.

## 8. Inspecting the UI

- Visual Studio **Live Visual Tree** shows how many elements exist; a list that shows thousands of live rows means virtualization is off.
- **Snoop** or similar tools show the tree and binding errors at runtime.
- The VS **Performance Profiler**, UI analysis tools, show time in layout and rendering versus your own code.
- The WPF **Performance Profiling Tools** (Perforator) can show software-rendered areas and dirty regions in older setups.
- Test in **Release** without the debugger attached; Debug builds and attached debuggers can make WPF several times slower, which can make a minor problem look major.
