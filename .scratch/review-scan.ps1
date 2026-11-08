$root = 'D:\Projects\dotnetschool\dotnet\src'
$files = Get-ChildItem -Path $root -Recurse -Filter *.cs -File |
  Where-Object { $_.FullName -notmatch '\\(bin|obj|Migrations)\\' }

$checks = [ordered]@{
  'async void'          = 'async\s+void'
  '.Result / .Wait()'   = '\.Result\b|\.Wait\(\)'
  'catch Exception'     = 'catch\s*\(\s*Exception'
  'empty catch'         = 'catch\s*(\([^)]*\))?\s*\{\s*\}'
  'TODO/FIXME/HACK'     = 'TODO|FIXME|HACK|XXX'
  'NotImplemented'      = 'NotImplementedException'
  'SuppressMessage'     = 'SuppressMessage'
  '#pragma warning'     = '#pragma\s+warning'
  'ServiceLocator'      = 'ServiceLocator|static\s+.*ServiceProvider'
  'Dispatcher.Invoke'   = 'Dispatcher\.Invoke\('
  'Thread.Sleep'        = 'Thread\.Sleep'
  'new HttpClient'      = 'new\s+HttpClient'
  'DateTime.Now'        = 'DateTime\.Now'
  'GC.Collect'          = 'GC\.Collect'
}

foreach ($k in $checks.Keys) {
  $hits = $files | Select-String -Pattern $checks[$k] -AllMatches -ErrorAction SilentlyContinue
  $n = 0
  foreach ($h in $hits) { $n += $h.Matches.Count }
  '{0,-22} {1,6}' -f $k, $n
}
