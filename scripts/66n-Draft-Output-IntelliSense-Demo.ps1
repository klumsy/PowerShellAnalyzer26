# Open this file in the editor. No workspace or module import is needed.
# Change Extension to ExtTypo, put the caret after Ext, and press Ctrl+Space.
# Tab restores Extension without changing the rest of the pipeline.

function Get-PsaDraftScriptFile {
    [OutputType([System.IO.FileInfo])]
    param()
    [System.IO.FileInfo]::new($PSCommandPath)
}

Get-PsaDraftScriptFile | Select-Object -Property Name,Extension

# To try member or method completion, replace the last pipeline with:
# $sample = Get-PsaDraftScriptFile
# $sample.LastWriteTime
# For a mid-token correction, change LastWriteTime to LastWriteTypo and
# place the caret after LastWrite. Ctrl+Space offers the matching member.
