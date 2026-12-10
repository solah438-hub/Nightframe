$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
[xml]$palette = Get-Content -Raw (Join-Path $project 'App.xaml')
[xml]$window = Get-Content -Raw (Join-Path $project 'MainWindow.xaml')
$paletteColors = @{}
foreach ($brush in $palette.SelectNodes("//*[local-name()='SolidColorBrush']")) {
    $key = $brush.GetAttribute('Key', 'http://schemas.microsoft.com/winfx/2006/xaml')
    if ($key) { $paletteColors[$key] = $brush.GetAttribute('Color') }
}

function Get-Background($name) {
    $node = $window.SelectSingleNode("//*[@*[local-name()='Name' and .='$name']]")
    if (!$node) { throw "Missing surface: $name" }
    $node.GetAttribute('Background')
}

function Convert-Color([string]$hex) {
    $hex = $hex.TrimStart('#')
    if ($hex.Length -eq 6) { $hex = "FF$hex" }
    if ($hex -notmatch '^[\dA-Fa-f]{8}$') { throw "Cannot verify color $hex" }
    foreach ($offset in 2,4,6,0) { [Convert]::ToInt32($hex.Substring($offset, 2), 16) / 255.0 }
}

function Blend($top, $bottom) {
    for ($channel = 0; $channel -lt 3; $channel++) {
        $top[$channel] * $top[3] + $bottom[$channel] * (1 - $top[3])
    }
    1
}

function Get-Luminance($rgb) {
    $weights = .2126, .7152, .0722
    $result = 0.0
    for ($channel = 0; $channel -lt 3; $channel++) {
        $value = $rgb[$channel]
        if ($value -le .04045) { $linear = $value / 12.92 }
        else { $linear = [Math]::Pow(($value + .055) / 1.055, 2.4) }
        $result += $weights[$channel] * $linear
    }
    $result
}

function Assert-Contrast([string]$name, $text, $surface, [double]$minimum = 4.5) {
    $textValue = Get-Luminance $text
    $surfaceValue = Get-Luminance $surface
    $ratio = ([Math]::Max($textValue, $surfaceValue) + .05) / ([Math]::Min($textValue, $surfaceValue) + .05)
    if ($ratio -lt $minimum) { throw ('{0} contrast is {1:N2}:1. Minimum is {2}:1.' -f $name, $ratio, $minimum) }
    [pscustomobject]@{ Surface = $name; Ratio = [Math]::Round($ratio, 2); Minimum = $minimum }
}

$white = Convert-Color '#FFFFFF'
$body = Convert-Color '#ECF1EF'
$muted = Convert-Color '#A5B8B6'
$ink = Convert-Color '#142022'
$gold = Convert-Color '#EBC282'
$hover = Convert-Color $paletteColors.NightframeButtonHoverTint
$pressed = Convert-Color $paletteColors.NightframeButtonPressTint
$button = Convert-Color $paletteColors.ButtonBackground
$buttonText = Convert-Color $paletteColors.ButtonForeground
$search = $window.SelectSingleNode("//*[@*[local-name()='Name' and .='Search']]")
if (!$search) { throw 'Search control not found' }
function Get-SearchColor($name) {
    $item = $search.SelectSingleNode(".//*[local-name()='SolidColorBrush' and @*[local-name()='Key' and .='$name']]")
    Convert-Color $item.GetAttribute('Color')
}

foreach ($name in 'Root','CaptionStrip','NavigationStrip','DetailSheet') {
    Assert-Contrast $name $body (Convert-Color (Get-Background $name))
}
foreach ($entry in @(
    @{name='Settings sidebar'; color='#131D20'},
    @{name='Settings detail pane'; color='#121B1E'},
    @{name='Settings control row'; color='#182528'},
    @{name='Selected category'; color='#34332D'},
    @{name='Context menu'; color=$paletteColors.MenuFlyoutPresenterBackground},
    @{name='Dropdown'; color=$paletteColors.ComboBoxDropDownBackground},
    @{name='Dropdown selected'; color=$paletteColors.ComboBoxItemBackgroundSelected},
    @{name='Artwork placeholder light end'; color='#2F4345'},
    @{name='Player overlay'; color='#101719'},
    @{name='Installer guide'; color='#101719'}
)) {
    Assert-Contrast $entry.name $body (Convert-Color $entry.color)
    Assert-Contrast ($entry.name + ' muted text') $muted (Convert-Color $entry.color)
}
foreach ($state in 'TextControlBackground','TextControlBackgroundPointerOver','TextControlBackgroundFocused') {
    Assert-Contrast $state (Get-SearchColor 'TextControlPlaceholderForeground') (Get-SearchColor $state)
}
Assert-Contrast 'Search focus' (Get-SearchColor 'TextControlBorderBrushFocused') (Get-SearchColor 'TextControlBackgroundFocused') 3
Assert-Contrast 'Hero text over white artwork' $body (Blend (Convert-Color (Get-Background 'HeroCopy')) $white)
Assert-Contrast 'Hero accent text over white artwork' $gold (Blend (Convert-Color (Get-Background 'HeroCopy')) $white)
Assert-Contrast 'Default button' $buttonText $button
Assert-Contrast 'Default button hovered' $buttonText (Blend $hover $button)
Assert-Contrast 'Default button pressed' $buttonText (Blend $pressed $button)
Assert-Contrast 'Accent button' $ink $gold
Assert-Contrast 'Accent button hovered' $ink (Blend $hover $gold)
Assert-Contrast 'Accent button pressed' $ink (Blend $pressed $gold)
Assert-Contrast 'Close button hover over caption strip' $body (Blend (Convert-Color '#88AE4650') (Convert-Color (Get-Background 'CaptionStrip')))
