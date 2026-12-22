using Microsoft.CodeAnalysis;

namespace GenJsonConfig.Generators;

/// <summary>
/// ジェネレータが報告する診断の定義。
/// </summary>
internal static class GeneratorDiagnostics {
	/// <summary>診断のカテゴリ名。</summary>
	private const string Category = "GenJsonConfig";

	/// <summary>
	/// 生成中に予期しない例外が発生した（従来からの ID を維持する）。
	/// </summary>
	public static readonly DiagnosticDescriptor UnexpectedError = new(
		"RJG001", "JsonDtoGenerator Error", "{0}", "JsonDtoGenerator",
		DiagnosticSeverity.Warning, isEnabledByDefault: true);

	/// <summary>
	/// ネスト型・ジェネリック型など、DTO 生成に対応していない型に属性が付いている。
	/// </summary>
	public static readonly DiagnosticDescriptor UnsupportedType = new(
		"GJC001", "Unsupported type",
		"'{0}' は {1} のため DTO を生成できません",
		Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

	/// <summary>
	/// 同じ基底型の中で型識別子が重複している。
	/// </summary>
	public static readonly DiagnosticDescriptor DuplicateDiscriminator = new(
		"GJC002", "Duplicate type discriminator",
		"型識別子 '{0}' は基底型 '{1}' の中で '{2}' と重複しています",
		Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

	/// <summary>
	/// <c>[JsonConfigDerivedType]</c> が付いているが、DTO 生成対象のポリモーフィックな基底型が見つからない。
	/// </summary>
	public static readonly DiagnosticDescriptor DerivedTypeWithoutBase = new(
		"GJC003", "Derived type without polymorphic base",
		"'{0}' には [JsonConfigDerivedType] が付いていますが、DTO 生成対象のインターフェースまたは抽象クラスの基底が見つからないため無視されます",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	/// <summary>
	/// null になりうるコレクションやラッパー型に、新しいインスタンスを代入できない。
	/// </summary>
	public static readonly DiagnosticDescriptor NullableCollectionNotAssignable = new(
		"GJC004", "Nullable collection or wrapper cannot be instantiated",
		"コレクションまたはラッパー型の '{0}' は null の可能性がありますが、public な setter と引数なしコンストラクタがないため、null のときは値を復元できません",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	/// <summary>
	/// ポリモーフィックな基底型を複数持つ派生型（最初の 1 つにしか登録できない）。
	/// </summary>
	public static readonly DiagnosticDescriptor MultiplePolymorphicBases = new(
		"GJC005", "Multiple polymorphic bases",
		"'{0}' は DTO 生成対象の基底型を複数持っていますが、登録されるのは '{1}' だけです。'{2}' 型のプロパティには保存できません",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);
}