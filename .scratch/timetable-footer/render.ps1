$ErrorActionPreference = 'Stop'
$bin = Join-Path $PSScriptRoot 'artifacts/bin/Pencil2.App/debug'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
[System.Reflection.Assembly]::LoadFrom((Join-Path $bin 'Pencil2.UI.dll')) | Out-Null
[System.Reflection.Assembly]::LoadFrom((Join-Path $bin 'Pencil2.Application.dll')) | Out-Null
[System.Reflection.Assembly]::LoadFrom((Join-Path $bin 'Pencil2.App.dll')) | Out-Null
$wpf = [System.Windows.Application]::new()
$wpf.ShutdownMode = 'OnExplicitShutdown'
foreach ($name in @('Colors.Light.xaml', 'Pencil.xaml')) {
    $dictionary = [System.Windows.ResourceDictionary]::new()
    $dictionary.set_Source([uri]('pack://application:,,,/Pencil2.UI;component/Themes/' + $name))
    $wpf.Resources.MergedDictionaries.Add($dictionary)
}
function Descendants($parent) {
    for ($i = 0; $i -lt [System.Windows.Media.VisualTreeHelper]::GetChildrenCount($parent); $i++) {
        $child = [System.Windows.Media.VisualTreeHelper]::GetChild($parent, $i)
        $child
        Descendants $child
    }
}
function Render($element, $fileName, $width) {
    $element.Measure([System.Windows.Size]::new($width, 1000))
    $height = [Math]::Ceiling($element.DesiredSize.Height)
    $element.Arrange([System.Windows.Rect]::new(0, 0, $width, $height))
    $element.UpdateLayout()
    $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($width, $height, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($element)
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [System.IO.File]::Create((Join-Path $PSScriptRoot $fileName))
    try { $encoder.Save($stream) } finally { $stream.Dispose() }
}
$names = @(
    @('عربية', 'ليلى المهيلي'), @('إنجليزية', 'أمل بيدان'),
    @('تربية بدنية', 'محمد أمين الشيخ'), @('فلسفة', 'يوسف الزهري'),
    @('فرنسية', 'شيماء الكلوش'), @('اجتماعيات', 'عبد الرحيم الميلودي'),
    @('فيزياء', 'حياة جابر'), @('رياضيات', 'كوثر أشريكة'),
    @('تربية إسلامية', 'محمد وردي'), @('علوم', 'حنان الكريمي')
)
$entries = @($names | ForEach-Object { [Pencil2.App.Timetable.SubjectTeacherAssignment]::new($_[0], $_[1]) })
$rows = [System.Collections.Generic.List[object]]::new()
for ($r = 0; $r -lt 4; $r++) {
    $cells = [System.Collections.Generic.List[object]]::new()
    for ($c = 0; $c -lt 3; $c++) {
        $index = $c * 4 + $r
        if ($index -lt $entries.Count) { $cells.Add($entries[$index]) }
        else { $cells.Add([Pencil2.App.Timetable.SubjectTeacherAssignment]::new('', '')) }
    }
    $rows.Add($cells)
}
$context = [pscustomobject]@{
    IsBusy = $false; IsEmpty = $false; ActiveTabIndex = 1
    ClassTeacherRosterRows = $rows
    TeacherAssignedClassesText = '2BACSH-1 + 2BACSH-2 + 2BACSH-3 + TCLSH-4 + TCSF-4 + TCSF-5'
}
$page = [Pencil2.App.Timetable.Views.TimetableView]::new()
$page.DataContext = $context
$page.Measure([System.Windows.Size]::new(1400, 1600))
$page.Arrange([System.Windows.Rect]::new(0, 0, 1400, 1600))
$page.UpdateLayout()
$tabs = @(Descendants $page | Where-Object { $_ -is [System.Windows.Controls.TabControl] })[0]
foreach ($tabIndex in @(1, 0)) {
    $tabs.SelectedIndex = $tabIndex
    $page.UpdateLayout()
    $footer = @(Descendants $page | Where-Object {
        $_ -is [System.Windows.Controls.Border] -and
        [System.Windows.Automation.AutomationProperties]::GetName($_).StartsWith('لائحة')
    })[0]
    if ($null -eq $footer) { throw "Footer missing for tab $tabIndex" }
    $parent = $footer.Parent
    $parent.Children.Remove($footer)
    $footer.DataContext = $context
    if ($tabIndex -eq 1) {
        Render $footer 'class-footer.png' 1100
        Render $footer 'class-footer-narrow.png' 650
        $labels = @(Descendants $footer | Where-Object { $_ -is [System.Windows.Controls.TextBlock] } | ForEach-Object Text)
        if (@($labels | Where-Object { $_ -eq 'المادة' }).Count -ne 3) { throw 'Missing subject headings' }
        if (@($labels | Where-Object { $_ -eq 'الأستاذ' }).Count -ne 3) { throw 'Missing teacher headings' }
        if ($labels -notcontains 'حنان الكريمي') { throw 'Last assignment missing' }
    } else { Render $footer 'teacher-footer.png' 1100 }
}
Write-Output 'Both footer layouts rendered; all column headings and the final assignment are present.'
