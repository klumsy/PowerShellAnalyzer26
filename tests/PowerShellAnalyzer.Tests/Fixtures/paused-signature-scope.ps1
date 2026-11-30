function Get-PsaFrameSignature { param([switch]$ScriptOnly) }

function Invoke-PsaSignatureCaller {
    function Get-PsaFrameSignature { param([switch]$CallerOnly) }
    Invoke-PsaSignatureLeaf
}

function Invoke-PsaSignatureLeaf {
    function Get-PsaFrameSignature {
        [CmdletBinding(DefaultParameterSetName = 'ByName')]
        param(
            [Parameter(ParameterSetName = 'ByName', Mandatory, Position = 0)]
            [string]$LeafName,
            [Parameter(ParameterSetName = 'ById', Mandatory)]
            [int]$LeafId
        )
        throw 'Signature help ran the function body'
    }
    function Get-PsaReplacementSignature { param([int]$Replacement) }
    Set-Alias -Name psa-frame-signature -Value Get-PsaFrameSignature -Scope Local
    $null = 'pause here'
}

Invoke-PsaSignatureCaller
Invoke-PsaSignatureCaller
