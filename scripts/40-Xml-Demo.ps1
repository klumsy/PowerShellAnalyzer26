# Run this script, then choose XML > Elements > XPath.
# Try //feature[@status='Ready'] or /catalog/owners/owner[2].
# Pick a match and choose Copy or Save to reuse it as standalone XML.
[xml]@"
<catalog generated="$(Get-Date -Format o)">
  <module name="PowerShellAnalyzer" version="2026.03">
    <feature name="ResultsExplorer" status="Ready" />
    <feature name="PropertyGrid" status="Ready" />
    <feature name="HtmlPane" status="Ready" />
    <feature name="ChartWorkspace" status="Ready" />
  </module>
  <owners>
    <owner team="Platform" lead="Avery" />
    <owner team="UX" lead="Design" />
  </owners>
</catalog>
"@
