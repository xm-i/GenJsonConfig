; Unshipped analyzer release
; https://github.com/dotnet/roslyn/blob/main/src/RoslynAnalyzers/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
GJC001 | GenJsonConfig | Error | DTO 生成に対応していない型（ネスト型・ジェネリック型）
GJC002 | GenJsonConfig | Error | 同じ基底型の中で型識別子が重複している
GJC003 | GenJsonConfig | Warning | [JsonConfigDerivedType] の基底型が見つからない
GJC004 | GenJsonConfig | Warning | null 許容のコレクションを new できない
GJC005 | GenJsonConfig | Warning | ポリモーフィックな基底型を複数持つ
