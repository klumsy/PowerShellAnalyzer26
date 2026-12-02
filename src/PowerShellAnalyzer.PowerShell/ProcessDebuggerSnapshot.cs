using System.Globalization;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class ProcessDebuggerSnapshot
{
    private const int MaxFrames = 64;
    private const int MaxLocals = 256;
    private const int MaxLocalsPerFrame = 128;
    private const int MaxText = 2048;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // Project in the paused process before PSRP can serialize live objects or adapted properties.
    // Send a bounded, flat list so the remoting serialization depth does not cut off nested members.
    internal static string BuildScript(IEnumerable<string> hiddenNames) => $$"""
        $ErrorActionPreference = 'Stop'
        $psaFrames = @(Microsoft.PowerShell.Utility\Get-PSCallStack)
        $psaScope = @(Microsoft.PowerShell.Utility\Get-Variable -Scope 1 -ErrorAction Ignore)
        $psaHidden = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($psaName in @({{string.Join(", ", hiddenNames.Select(name => "'" + name.Replace("'", "''", StringComparison.Ordinal) + "'"))}})) {
            $null = $psaHidden.Add($psaName)
        }
        $psaRows = [System.Collections.Generic.List[object]]::new()
        $psaAncestors = [System.Collections.Generic.HashSet[object]]::new([System.Collections.Generic.ReferenceEqualityComparer]::Instance)
        $psaBudget = @{ Nodes = {{DebuggerLocalStructureCapture.MaxNodesPerStop}}; Local = 0; Locals = {{MaxLocals}} }
        $psaGetType = [object].GetMethod('GetType')
        $psaCulture = [System.Globalization.CultureInfo]::InvariantCulture
        $psaStoredVariable = {
            param([psvariable] $variable)
            $type = $psaGetType.Invoke($variable, $null)
            $type -eq [psvariable] -or $type.FullName -ceq 'System.Management.Automation.LocalVariable'
        }
        $psaInvocation = $null
        foreach ($psaVariable in $psaScope) {
            if ($psaVariable.Name -ieq 'MyInvocation' -and (& $psaStoredVariable $psaVariable)) {
                $psaInvocation = $psaVariable.psbase.Value
                break
            }
        }
        $psaCapture = {
            param([string] $label, $value, [int] $depth, [bool] $notRead = $false)
            $row = [pscustomobject]@{ Kind = 'Type'; Name = $label; Depth = $depth; Type = 'null'; Text = '<type only>' }
            $psaRows.Add($row)
            if ($notRead) { $row.Kind = 'Unread'; $row.Text = 'Not read'; return }
            if ($null -eq $value) { $row.Kind = 'Scalar'; $row.Text = '<null>'; return }
            $raw = $value.psobject.BaseObject
            $type = $psaGetType.Invoke($raw, $null)
            if ($null -eq $type -or $type.FullName.Length -gt {{MaxText}}) { return }
            $row.Type = $type.FullName
            if ($raw -is [securestring] -or $raw -is [pscredential]) {
                $row.Kind = 'Sensitive'; $row.Text = '<redacted>'; return
            }
            if ($type -eq [string]) {
                if ($raw.psbase.Length -le {{MaxText}}) { $row.Kind = 'Scalar'; $row.Text = $raw }
                else { $row.Kind = 'Preview'; $row.Text = $raw.psbase.Substring(0, 317) + '...' }
                return
            }
            if ($type.IsPrimitive -and $type -ne [intptr] -and $type -ne [uintptr] -or $type -eq [decimal] -or $type -eq [guid]) {
                $row.Kind = 'Scalar'
                $row.Text = if ($type -eq [bool] -or $type -eq [char] -or $type -eq [guid]) { $raw.psbase.ToString() }
                    else { $raw.psbase.ToString($psaCulture) }
                return
            }
            if ($type -eq [datetime] -or $type -eq [datetimeoffset] -or $type -eq [timespan]) {
                $row.Kind = 'Scalar'
                $format = if ($type -eq [timespan]) { 'c' } else { 'o' }
                $row.Text = $raw.psbase.ToString($format, $psaCulture); return
            }
            $count = 0
            if ($type.IsSZArray) {
                $count = $raw.psbase.Length
                $row.Text = "$count items"
            } elseif ($type -eq [System.Collections.Hashtable] -or $type -eq [System.Collections.Specialized.OrderedDictionary]) {
                $count = $raw.psbase.Count
                $row.Text = "$count entries"
            } elseif ($type -eq [System.Management.Automation.PSCustomObject]) {
                $row.Text = 'PowerShell property bag'
            } else { return }
            $row.Kind = 'Structure'
            $identity = if ($type -eq [System.Management.Automation.PSCustomObject]) { $value.psobject } else { ,$raw }
            if (-not $psaAncestors.Add($identity)) { $row.Text = '<cycle>'; return }
            try {
                $limit = [Math]::Min({{DebuggerLocalStructureCapture.MaxMembersPerBranch}}, [Math]::Min($psaBudget.Nodes, $psaBudget.Local))
                if ($depth -ge {{DebuggerLocalStructureCapture.MaxDepth}} -or $limit -le 0) { $row.Text += ' (capture limit)'; return }
                if ($type.IsSZArray) {
                    for ($index = 0; $index -lt $count; $index++) {
                        if ($index -ge $limit -or $psaBudget.Nodes -le 0 -or $psaBudget.Local -le 0) { $row.Text += ' (capture limit)'; break }
                        $psaBudget.Nodes--; $psaBudget.Local--
                        & $psaCapture "[$index]" ($raw.psbase.GetValue($index)) ($depth + 1)
                    }
                } elseif ($type -eq [System.Management.Automation.PSCustomObject]) {
                    $index = 0
                    foreach ($member in $value.psobject.Properties) {
                        if ($index -ge $limit -or $psaBudget.Nodes -le 0 -or $psaBudget.Local -le 0) { $row.Text += ' (capture limit)'; break }
                        $psaBudget.Nodes--; $psaBudget.Local--; $index++
                        $name = & $psaShortName $member.psbase.Name
                        if ($psaGetType.Invoke($member, $null) -eq [System.Management.Automation.PSNoteProperty]) {
                            & $psaCapture $name $member.psbase.Value ($depth + 1)
                        } else { & $psaCapture $name $null ($depth + 1) $true }
                    }
                } else {
                    $entries = $raw.psbase.GetEnumerator()
                    for ($index = 0; $index -lt $count -and $entries.psbase.MoveNext(); $index++) {
                        if ($index -ge $limit -or $psaBudget.Nodes -le 0 -or $psaBudget.Local -le 0) { $row.Text += ' (capture limit)'; break }
                        $key = $entries.psbase.Key
                        $name = if ($key -is [string]) { "['" + (& $psaShortName $key).psbase.Replace("'", "''") + "']" } else { "[entry $index]" }
                        $psaBudget.Nodes--; $psaBudget.Local--
                        & $psaCapture $name $entries.psbase.Value ($depth + 1)
                    }
                }
            } catch [System.InvalidOperationException] {
                $row.Text += ' (changed during capture)'
            } finally { $null = $psaAncestors.Remove($identity) }
        }
        $psaShortName = {
            param([string] $name)
            if ($name.psbase.Length -gt 96) { $name.psbase.Substring(0, 93) + '...' } else { $name }
        }
        $psaFrameIndex = 0
        foreach ($psaFrame in $psaFrames) {
            if ($psaFrame -isnot [System.Management.Automation.CallStackFrame]) { continue }
            if ([object]::ReferenceEquals($psaFrame.InvocationInfo, $MyInvocation)) { continue }
            if ($psaFrameIndex -ge {{MaxFrames}}) { break }
            $psaFrameIndex++
            $psaColumn = if ($null -eq $psaFrame.Position) { 0 } else { $psaFrame.Position.StartColumnNumber }
            $psaRows.Add([pscustomobject]@{ Kind = 'Frame'; Name = (& $psaShortName $psaFrame.FunctionName);
                Path = $psaFrame.ScriptName; Line = $psaFrame.ScriptLineNumber; Column = $psaColumn })
            if ($psaBudget.Locals -le 0) { continue }
            $psaFrameLocals = {{MaxLocalsPerFrame}}
            $psaVariables = if ([object]::ReferenceEquals($psaInvocation, $psaFrame.InvocationInfo)) { $psaScope }
                else { $psaFrame.GetFrameVariables().Values }
            foreach ($psaVariable in $psaVariables) {
                if ($psaFrameLocals -le 0 -or $psaBudget.Locals -le 0) { break }
                if ($psaHidden.Contains($psaVariable.Name) -or $psaVariable.Name.Length -gt 256) { continue }
                if (-not (& $psaStoredVariable $psaVariable)) { continue }
                $psaFrameLocals--; $psaBudget.Locals--
                $psaBudget.Local = {{DebuggerLocalStructureCapture.MaxNodesPerLocal}}
                & $psaCapture $psaVariable.Name $psaVariable.psbase.Value 0
            }
        }
        $psaRows
        """;

    internal static IReadOnlyList<DebugCallStackFrameInfo> ReadFrames(IList<PSObject> items)
    {
        var frames = new List<DebugCallStackFrameInfo>();
        var i = 0;
        var remainingLocals = MaxLocals;
        var remainingNodes = DebuggerLocalStructureCapture.MaxNodesPerStop;
        while (i < items.Count && frames.Count < MaxFrames)
        {
            var item = items[i++];
            if (Get(item, "Kind") is not "Frame" || Get(item, "Name") is not string name || Get(item, "Line") is not int line)
                continue;
            var path = Get(item, "Path") is string { Length: <= 16384 } value ? value : string.Empty;
            var column = Get(item, "Column") is int offset ? offset : 0;
            var locals = new List<DebugVariableInfo>();
            while (i < items.Count && Get(items[i], "Kind") is not "Frame" && locals.Count < MaxLocalsPerFrame && remainingLocals > 0)
            {
                if (ReadRow(items[i++], depth: 0) is not { } row) continue;
                remainingLocals--;
                var localNodes = DebuggerLocalStructureCapture.MaxNodesPerLocal;
                var members = ReadMembers(1, ref localNodes);
                var scalar = row.Kind == "Scalar" && TryReadScalar(row.Type, row.Text, out var raw) ? DebuggerLocalPreview.Capture(row.Name, raw) : null;
                locals.Add(scalar ?? new(row.Name, row.Type, row.Text, null, IsTypeOnly: row.Kind is "Type" or "Sensitive" or "Unread")
                {
                    IsSummary = row.Kind is "Preview" or "Structure",
                    CapturedStructure = row.Kind == "Structure" ? new(row.Text, members) : null
                });
            }
            frames.Add(new(frames.Count, Clean(name, 96), path, line, column, path.Length == 0 ? name : $"{path}:{line}",
                locals.OrderBy(static local => local.Name, StringComparer.OrdinalIgnoreCase).ToArray()));
        }
        return frames;

        IReadOnlyList<DebugCapturedLocalMember> ReadMembers(int depth, ref int localNodes)
        {
            if (depth > DebuggerLocalStructureCapture.MaxDepth) return [];
            var members = new List<DebugCapturedLocalMember>();
            while (i < items.Count && ReadRow(items[i], depth) is { } row)
            {
                if (localNodes <= 0 || remainingNodes <= 0 || members.Count == DebuggerLocalStructureCapture.MaxMembersPerBranch) break;
                i++;
                localNodes--;
                remainingNodes--;
                members.Add(new(Clean(row.Name, 128), Clean(row.Text, 320), row.Kind == "Unread" ? null : Clean(row.Type, 320),
                    ReadMembers(depth + 1, ref localNodes)));
            }
            return members.ToArray();
        }
    }

    private static WireRow? ReadRow(PSObject item, int depth) => Get(item, "Kind") is string kind &&
        kind is "Scalar" or "Structure" or "Type" or "Sensitive" or "Unread" or "Preview" && Equals(Get(item, "Depth"), depth) &&
        Get(item, "Name") is string { Length: > 0 and <= 256 } name && Get(item, "Type") is string { Length: <= MaxText } type &&
        Get(item, "Text") is string { Length: <= MaxText } text ? new(kind, name, type, text) : null;

    private static object? Get(PSObject row, string name) => row.Properties[name] is PSNoteProperty note ? note.Value : null;

    private static string Clean(string text, int limit) => new(text.Take(limit).Select(static ch => char.IsControl(ch) ||
        char.GetUnicodeCategory(ch) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : ch).ToArray());

    private static bool TryReadScalar(string type, string text, out object? value)
    {
        try
        {
            value = type switch
            {
                "null" => null,
                "System.String" => text,
                "System.Char" => char.Parse(text),
                "System.Boolean" => bool.Parse(text),
                "System.SByte" => sbyte.Parse(text, Invariant),
                "System.Byte" => byte.Parse(text, Invariant),
                "System.Int16" => short.Parse(text, Invariant),
                "System.UInt16" => ushort.Parse(text, Invariant),
                "System.Int32" => int.Parse(text, Invariant),
                "System.UInt32" => uint.Parse(text, Invariant),
                "System.Int64" => long.Parse(text, Invariant),
                "System.UInt64" => ulong.Parse(text, Invariant),
                "System.Single" => float.Parse(text, Invariant),
                "System.Double" => double.Parse(text, Invariant),
                "System.Decimal" => decimal.Parse(text, Invariant),
                "System.DateTime" => DateTime.ParseExact(text, "O", Invariant, DateTimeStyles.RoundtripKind),
                "System.DateTimeOffset" => DateTimeOffset.ParseExact(text, "O", Invariant, DateTimeStyles.None),
                "System.TimeSpan" => TimeSpan.ParseExact(text, "c", Invariant),
                "System.Guid" => Guid.ParseExact(text, "D"),
                _ => null
            };
            return value is not null || type == "null";
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        {
            value = null;
            return false;
        }
    }

    private sealed record WireRow(string Kind, string Name, string Type, string Text);
}
