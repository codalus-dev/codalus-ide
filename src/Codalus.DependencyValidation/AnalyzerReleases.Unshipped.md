; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
DV0001 | Architecture | Warning | Invalid dependency
DV1001 | Architecture | Warning | Invalid namespace name
DV1002 | Architecture | Warning | Dependency on unreferenceable namespace
DV1003 | Architecture | Warning | Disallowed namespace name
DV2001 | Architecture | Warning | Layer diagram presence
DV2002 | Architecture | Disabled | Unmapped types
DV3001 | Architecture | Warning | Missing link
DV9001 | Architecture | Warning | Architectural analysis found internal errors
DV0000 | Architecture | Hidden | LayerDependencyCollector (the IDE's Generate Dependencies; never reported)
