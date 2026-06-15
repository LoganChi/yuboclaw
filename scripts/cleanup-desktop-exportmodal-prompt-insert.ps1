$targetPath = 'D:\Job\self\Yubo.AI.Claw.Desktop\src\components\workspace\WorkspaceOverlays.tsx'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

$lines = [System.Collections.Generic.List[string]]::new()
$lines.AddRange([System.IO.File]::ReadAllLines($targetPath, [System.Text.Encoding]::UTF8))

$promptSubtitleIndexes = @()
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i].Trim() -eq '<div className="workspace-subtitle">Prompt Profile</div>') {
        $promptSubtitleIndexes += $i
    }
}

if ($promptSubtitleIndexes.Count -lt 2) {
    throw 'Did not find the duplicated Prompt Profile section to clean up.'
}

$startIndex = $promptSubtitleIndexes[1]
$endIndex = -1

for ($i = $startIndex; $i -lt ($lines.Count - 1); $i++) {
    $currentTrimmed = $lines[$i].Trim()
    $nextIndex = $i + 1
    while ($nextIndex -lt $lines.Count -and [string]::IsNullOrWhiteSpace($lines[$nextIndex])) {
        $nextIndex++
    }

    if ($nextIndex -ge $lines.Count) {
        break
    }

    $nextTrimmed = $lines[$nextIndex].Trim()

    if ($currentTrimmed -eq '</div>' -and $nextTrimmed -eq '<div className="workspace-modal__footer">') {
        $endIndex = $i - 1
        break
    }
}

if ($endIndex -lt $startIndex) {
    throw 'Failed to locate the end of the duplicated Prompt Profile section.'
}

$lines.RemoveRange($startIndex, $endIndex - $startIndex + 1)
[System.IO.File]::WriteAllLines($targetPath, $lines, $utf8NoBom)
