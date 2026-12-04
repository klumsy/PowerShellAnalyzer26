using module './RelaySamples.psm1'

# Shift+F12 on Report locates its numeric overload and the matching call in Evening.ps1.
# Try the shortcut again on PsaRelaySample, Station, or Reviewing.
[PsaRelaySample]::new('North Pier').Report(3)
[PsaRelaySample]::new('North Pier').Report('calibration')
