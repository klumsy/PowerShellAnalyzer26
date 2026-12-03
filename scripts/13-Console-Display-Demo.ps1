# Set View > Console Display to Fixed columns (50) and run region 1.
# Switch to Fit to output pane or widen the fixed width and run region 1 again.
# The Console table changes; Results Explorer keeps the entire Description.
#region @1 Field service report
[pscustomobject]@{ Station = 'North Pier'; Reading = 24; Description = 'Inspection completed after replacing all three sensor assemblies.' }
[pscustomobject]@{ Station = 'High Ridge'; Reading = 19; Description = 'Calibration accepted; the original readings were kept for comparison.' }
[pscustomobject]@{ Station = 'Cedar Point'; Reading = 32; Description = 'Recheck the antenna mount before marking this station ready.' }
#endregion

#region @2 Native host geometry
[pscustomobject]@{
    BufferColumns = $Host.UI.RawUI.BufferSize.Width
    WindowColumns = $Host.UI.RawUI.WindowSize.Width
}
#endregion
