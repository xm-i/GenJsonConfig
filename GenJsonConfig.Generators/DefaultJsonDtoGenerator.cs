using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace GenJsonConfig.Generators;

/// <summary>
/// Domain Model から JSON シリアライズ用の DTO (Data Transfer Object) と
/// 相互変換メソッド（<c>CreateModel</c> / <c>CreateJson</c>）を自動生成する Incremental Generator。
/// <para>
/// ラッパー型・コレクション型の判定は戦略パターン（<see cref="IPropertyStrategy"/> チェーン）に委譲しており、
/// <c>[assembly: RegisterJsonConfigWrapper]</c> 属性による任意のラッパー型の登録が可能。
/// </para>
/// <para>
/// System.Text.Json のポリモーフィズム（JsonPolymorphic / JsonDerivedType）もサポートします。
/// </para>
/// </summary>
[Generator]
public class DefaultJsonDtoGenerator : IIncrementalGenerator {

	// --------------------------------------------------------
	// 定数・フォーマット定義
	// --------------------------------------------------------

	/// <summary>
	/// 型シンボルを完全修飾名（<c>global::</c> プレフィックス付き、nullable 修飾子付き）で
	/// 文字列化するフォーマット。生成コードに埋め込む型名に使用する。
	/// </summary>
	private static readonly SymbolDisplayFormat FullyQualifiedFormat = new SymbolDisplayFormat(
		globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
		miscellaneousOptions:
			SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
			SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
			SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
	);

	/// <summary>
	/// コンパイルごとの <see cref="WrapperRegistry"/> のキャッシュ。
	/// 参照アセンブリの走査は重いため、同じコンパイルに対しては 1 回だけ構築する。
	/// </summary>
	private static readonly ConditionalWeakTable<Compilation, WrapperRegistry> WrapperRegistryCache = new();

	/// <summary>
	/// 基底クラスのプロパティを含めるかどうかを指定する、属性の名前付き引数の名前。
	/// </summary>
	private const string IncludeBasePropertiesArgumentName = "IncludeBaseProperties";

	// --------------------------------------------------------
	// 属性名定数（protected virtual にして派生クラスで差し替え可能）
	// --------------------------------------------------------

	/// <summary>DTO 生成のトリガーとなる属性の完全修飾名。</summary>
	protected virtual string TargetAttribute {
		get;
	}
		= "GenJsonConfig.Attributes.GenerateJsonConfigDtoAttribute";

	/// <summary>プロパティをDTO生成対象から除外する属性の完全修飾名。</summary>
	protected virtual string ExcludePropertyAttributeName {
		get;
	}
		= "GenJsonConfig.Attributes.ExcludePropertyAttribute";

	/// <summary>派生型を登録する属性の完全修飾名。</summary>
	protected virtual string DerivedTypeAttributeName {
		get;
	}
		= "GenJsonConfig.Attributes.JsonConfigDerivedTypeAttribute";

	/// <summary>プロパティが DI スコープを生成することを示す属性の完全修飾名。</summary>
	protected virtual string CreateScopePropertyAttributeName {
		get;
	}
		= "GenJsonConfig.Attributes.JsonConfigCreateScopeAttribute";

	// --------------------------------------------------------
	// プロパティ解決戦略チェーン
	// --------------------------------------------------------

	/// <summary>
	/// プロパティアクセス戦略のチェーン。
	/// <see cref="GetProperties"/> 内で先頭から順番に試行し、
	/// 最初に成功した戦略の <see cref="AccessStrategy"/> を採用する。
	/// 戦略の型が internal のため、差し替えは同じアセンブリ内（テスト等）からのみ可能。
	/// </summary>
	internal virtual IReadOnlyList<IPropertyStrategy> PropertyStrategies {
		get;
	}
		= new IPropertyStrategy[] {
			new WrapperPropertyStrategy(),
			new CollectionPropertyStrategy(),
			new PlainPropertyStrategy(),
		};

	// --------------------------------------------------------
	// 内部データクラス
	// --------------------------------------------------------

	/// <summary>
	/// null になりうるコレクションやラッパー型のプロパティを復元するときの扱い。
	/// </summary>
	private enum NullHandlingKind {
		/// <summary>null を考慮しない（従来どおり）。</summary>
		None,
		/// <summary>null なら新しいインスタンスを代入してから値を反映する。</summary>
		Instantiate,
		/// <summary>null なら復元をスキップする。</summary>
		Skip,
	}

	/// <summary>
	/// プロパティ 1 件の生成情報を保持する内部データクラス。
	/// <see cref="GetProperties"/> で作成し、<see cref="BuildConcreteDto"/> に渡す。
	/// </summary>
	private sealed class DtoPropertyInfo {
		/// <summary>プロパティ名（C# シンボル名と同一）。</summary>
		public string RawName {
			get;
		}

		/// <summary>生成コードに埋め込むプロパティ名（キーワードは <c>@</c> でエスケープ済み）。</summary>
		public string Name {
			get;
		}

		/// <summary>このプロパティに対して解決されたアクセス戦略。</summary>
		public AccessStrategy Strategy {
			get;
		}

		/// <summary>
		/// このプロパティを <c>CreateModel</c> 内で復元するとき、
		/// 子オブジェクトを独立した DI スコープで生成するかどうか。
		/// </summary>
		public bool CreateScope {
			get;
		}

		/// <summary>
		/// DTO にプロパティを宣言するかどうか。
		/// 継承元の DTO がすでに宣言している場合は false（変換処理のみ生成する）。
		/// </summary>
		public bool Declare {
			get; set;
		} = true;

		/// <summary>継承元の DTO にある、型の違う同名のプロパティを <c>new</c> で隠蔽するかどうか。</summary>
		public bool HidesBase {
			get; set;
		}

		/// <summary>null になりうるコレクションやラッパー型を復元するときの扱い。</summary>
		public NullHandlingKind NullHandling {
			get; set;
		}

		/// <summary>
		/// CreateJson で null を出力する条件のうち、プロパティ名に続く部分（例: <c>" is null"</c>）。
		/// チェックが不要な場合は null。
		/// </summary>
		public string? NullCheckSuffix {
			get; set;
		}

		/// <summary>
		/// <see cref="NullHandlingKind.Instantiate"/> のときに new する型の完全修飾名。
		/// </summary>
		public string? InstantiateTypeName {
			get; set;
		}

		/// <summary>要素型が DTO 生成対象かどうか（前方参照の探索対象かどうか）。</summary>
		public bool ElementIsDto {
			get; set;
		}

		/// <summary>
		/// <see cref="DtoPropertyInfo"/> を初期化する。
		/// </summary>
		public DtoPropertyInfo(string rawName, AccessStrategy strategy, bool createScope) {
			this.RawName = rawName;
			this.Name = EscapeIdentifier(rawName);
			this.Strategy = strategy;
			this.CreateScope = createScope;
		}
	}

	// --------------------------------------------------------
	// IIncrementalGenerator 実装
	// --------------------------------------------------------

	/// <summary>
	/// インクリメンタルジェネレータのエントリポイント。
	/// <c>ForAttributeWithMetadataName</c> で対象型ごとに生成結果（文字列のみの値）を作り、
	/// 型ごとの結果が変わらない限り再生成されないようにする。
	/// </summary>
	public void Initialize(IncrementalGeneratorInitializationContext context) {
		// DTO 生成対象型ごとの生成結果
		var outputs = context.SyntaxProvider
			.ForAttributeWithMetadataName(
				this.TargetAttribute,
				static (node, _) => node is ClassDeclarationSyntax or InterfaceDeclarationSyntax,
				(ctx, _) => this.BuildTypeOutput(ctx))
			.Where(static o => o is not null)
			.Select(static (o, _) => o!);

		// 派生型の情報（識別子の重複などの検出用）
		var derivedInfos = context.SyntaxProvider
			.ForAttributeWithMetadataName(
				this.DerivedTypeAttributeName,
				static (node, _) => node is ClassDeclarationSyntax,
				(ctx, _) => this.BuildDerivedTypeInfo(ctx))
			.Where(static d => d is not null)
			.Select(static (d, _) => d!);

		context.RegisterSourceOutput(
			outputs.Collect().Combine(derivedInfos.Collect()),
			static (spc, source) => Emit(spc, source.Left, source.Right));
	}

	/// <summary>
	/// 生成結果をソースとして追加し、診断を報告する。
	/// </summary>
	private static void Emit(SourceProductionContext context, ImmutableArray<TypeOutput> outputs, ImmutableArray<DerivedTypeInfo> derivedInfos) {
		// DTO 名が重複する場合のみ、ヒント名に名前空間を含める（ヒント名は大文字小文字を区別せずに一意である必要がある）
		var duplicatedNames = new HashSet<string>(outputs
			.Where(o => o.Source is not null)
			.GroupBy(o => o.DtoName, StringComparer.OrdinalIgnoreCase)
			.Where(g => g.Count() > 1)
			.Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
		var usedHintNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		foreach (var output in outputs) {
			foreach (var diagnostic in output.Diagnostics) {
				context.ReportDiagnostic(diagnostic.ToDiagnostic());
			}

			if (output.Source is null) {
				continue;
			}

			var baseName = duplicatedNames.Contains(output.DtoName)
				? $"{(output.Namespace.Length == 0 ? "global" : output.Namespace)}.{output.DtoName}"
				: output.DtoName;
			var hintName = $"{baseName}.g.cs";
			// 大文字小文字だけが違う型など、名前空間を含めても重複する場合は連番を付ける
			for (var i = 2; !usedHintNames.Add(hintName); i++) {
				hintName = $"{baseName}.{i}.g.cs";
			}
			context.AddSource(hintName, SourceText.From(output.Source, Encoding.UTF8));
		}

		// 派生型の検証：基底が見つからないもの、同じ基底内での識別子の重複
		foreach (var info in derivedInfos.Where(d => d.BaseTypeName is null)) {
			context.ReportDiagnostic(Diagnostic.Create(
				GeneratorDiagnostics.DerivedTypeWithoutBase,
				info.Location?.ToLocation() ?? Location.None,
				info.DerivedTypeName));
		}

		var groups = derivedInfos
			.Where(d => d.BaseTypeName is not null)
			.GroupBy(d => (d.BaseTypeName, d.Discriminator));
		foreach (var group in groups) {
			var ordered = group.OrderBy(d => d.DerivedTypeName, StringComparer.Ordinal).ToArray();
			foreach (var duplicate in ordered.Skip(1)) {
				context.ReportDiagnostic(Diagnostic.Create(
					GeneratorDiagnostics.DuplicateDiscriminator,
					duplicate.Location?.ToLocation() ?? Location.None,
					duplicate.Discriminator, duplicate.BaseTypeName, ordered[0].DerivedTypeName));
			}
		}
	}

	// --------------------------------------------------------
	// 収集フェーズ
	// --------------------------------------------------------

	/// <summary>
	/// 1 つの対象型について、生成するソースと診断をまとめた <see cref="TypeOutput"/> を作成する。
	/// 対象外の型（struct 等）の場合は null を返す。
	/// </summary>
	private TypeOutput? BuildTypeOutput(GeneratorAttributeSyntaxContext ctx) {
		if (ctx.TargetSymbol is not INamedTypeSymbol symbol) {
			return null;
		}

		// クラスまたはインターフェースのみ対象（record は構文で除外済み）
		if (symbol.TypeKind != Microsoft.CodeAnalysis.TypeKind.Class
		 && symbol.TypeKind != Microsoft.CodeAnalysis.TypeKind.Interface) {
			return null;
		}

		var ns = symbol.ContainingNamespace.IsGlobalNamespace
			? ""
			: symbol.ContainingNamespace.ToDisplayString();
		var dtoName = symbol.Name + "ForJson";
		var diagnostics = new List<DiagnosticInfo>();

		// ネスト型・ジェネリック型は未対応
		var unsupportedReason = GetUnsupportedReason(symbol);
		if (unsupportedReason is not null) {
			diagnostics.Add(new DiagnosticInfo(
				GeneratorDiagnostics.UnsupportedType,
				LocationInfo.From(symbol),
				symbol.ToDisplayString(),
				unsupportedReason));
			return new TypeOutput(dtoName, ns, null, diagnostics);
		}

		string? source = null;
		try {
			var registry = WrapperRegistryCache.GetValue(ctx.SemanticModel.Compilation, WrapperRegistry.Build);
			var resolverCtx = new ResolverContext(registry, this.IsDtoTarget, FullyQualifiedFormat, ctx.SemanticModel.Compilation);
			source = this.GenerateForSymbol(symbol, resolverCtx, diagnostics);
		} catch (Exception ex) {
			// 予期しない例外は警告 Diagnostic として報告し、他の型の生成を続行する
			diagnostics.Add(new DiagnosticInfo(GeneratorDiagnostics.UnexpectedError, LocationInfo.From(symbol), ex.Message));
		}

		return new TypeOutput(dtoName, ns, source, diagnostics);
	}

	/// <summary>
	/// 派生型の構文ノードから <see cref="DerivedTypeInfo"/> を作成する。識別子がない場合は null。
	/// </summary>
	private DerivedTypeInfo? BuildDerivedTypeInfo(GeneratorAttributeSyntaxContext ctx) {
		if (ctx.TargetSymbol is not INamedTypeSymbol symbol) {
			return null;
		}

		var discriminator = this.GetDiscriminator(symbol);
		if (discriminator is null) {
			return null;
		}

		return new DerivedTypeInfo(
			symbol.ToDisplayString(FullyQualifiedFormat),
			discriminator,
			this.FindPolymorphicBaseType(symbol),
			LocationInfo.From(symbol));
	}

	/// <summary>
	/// 型に付いた <c>[JsonConfigDerivedType]</c> の識別子を返す。付いていない場合は null。
	/// </summary>
	private string? GetDiscriminator(INamedTypeSymbol symbol) {
		foreach (var attr in symbol.GetAttributes()) {
			if (attr.AttributeClass?.ToDisplayString() == this.DerivedTypeAttributeName
			 && attr.ConstructorArguments.Length == 1
			 && attr.ConstructorArguments[0].Value is string s) {
				return s;
			}
		}
		return null;
	}

	/// <summary>
	/// DTO 生成に対応していない型の場合、その理由を返す。対応している場合は null。
	/// </summary>
	private static string? GetUnsupportedReason(INamedTypeSymbol symbol) {
		if (symbol.ContainingType is not null) {
			return "ネスト型（他の型の中で宣言された型）";
		}
		if (symbol.IsGenericType) {
			return "ジェネリック型";
		}
		return null;
	}

	/// <summary>
	/// DTO の継承元をたどり、最初に見つかるポリモーフィックな基底型
	/// （DTO 生成対象のインターフェースまたは抽象クラス）の完全修飾名を返す。
	/// 具象クラスしか継承していない場合や、継承元がない場合は null を返す。
	/// </summary>
	private string? FindPolymorphicBaseType(INamedTypeSymbol symbol) {
		var parent = this.GetInheritanceType(symbol);
		while (parent is { TypeKind: Microsoft.CodeAnalysis.TypeKind.Class, IsAbstract: false }) {
			parent = this.GetInheritanceType(parent);
		}
		return parent?.ToDisplayString(FullyQualifiedFormat);
	}

	/// <summary>
	/// DTO のアクセシビリティを返す。
	/// モデルまたは DTO の継承元のモデルが public でない場合は、公開範囲をそろえるため <c>internal</c> にする。
	/// </summary>
	private string GetDtoAccessibility(INamedTypeSymbol symbol) {
		if (symbol.DeclaredAccessibility != Accessibility.Public) {
			return "internal";
		}
		// ポリモーフィック DTO（抽象クラス）は継承元の DTO を持たない
		return !symbol.IsAbstract && this.GetInheritanceType(symbol) is { } parent
			? this.GetDtoAccessibility(parent)
			: "public";
	}

	/// <summary>
	/// プロパティの getter を public として呼び出せるかどうかを返す。
	/// setter だけをオーバーライドしている場合は、オーバーライド元の getter で判定する。
	/// </summary>
	private static bool HasPublicGetter(IPropertySymbol property) {
		for (var current = property; current is not null; current = current.OverriddenProperty) {
			if (current.GetMethod is { } getter) {
				return getter.DeclaredAccessibility == Accessibility.Public;
			}
		}
		return false;
	}

	/// <summary>
	/// ポリモーフィック DTO として生成される基底型（DTO 生成対象のインターフェースと抽象クラス）を列挙する。
	/// </summary>
	private IEnumerable<INamedTypeSymbol> GetPolymorphicBaseTypes(INamedTypeSymbol symbol) {
		foreach (var iface in symbol.AllInterfaces) {
			if (this.IsDtoTarget(iface)) {
				yield return iface;
			}
		}

		var baseType = symbol.BaseType;
		while (baseType != null && baseType.SpecialType != SpecialType.System_Object) {
			if (baseType.IsAbstract && this.IsDtoTarget(baseType)) {
				yield return baseType;
			}
			baseType = baseType.BaseType;
		}
	}

	// --------------------------------------------------------
	// 生成フェーズ
	// --------------------------------------------------------

	/// <summary>
	/// 型シンボルに <see cref="TargetAttribute"/> が付いているかどうかを返す。
	/// </summary>
	private bool HasGenerateJsonDtoAttribute(INamedTypeSymbol symbol) {
		return this.GetTargetAttribute(symbol) is not null;
	}

	/// <summary>
	/// 型シンボルに付いた <see cref="TargetAttribute"/> を返す。付いていない場合は null。
	/// </summary>
	private AttributeData? GetTargetAttribute(INamedTypeSymbol symbol) {
		foreach (var attr in symbol.GetAttributes()) {
			if (attr.AttributeClass?.ToDisplayString() == this.TargetAttribute) {
				return attr;
			}
		}
		return null;
	}

	/// <summary>
	/// 型が DTO 生成対象（属性付きで、かつ対応している型）かどうかを返す。
	/// 生成対象でない型は、プロパティの型としては通常の型と同じように扱う。
	/// </summary>
	private bool IsDtoTarget(INamedTypeSymbol symbol) {
		return this.HasGenerateJsonDtoAttribute(symbol) && GetUnsupportedReason(symbol) is null;
	}

	/// <summary>
	/// 属性の名前付き引数で、基底クラスのプロパティを含めるよう指定されているかどうかを返す。
	/// </summary>
	private bool GetIncludeBaseProperties(INamedTypeSymbol symbol) {
		var attr = this.GetTargetAttribute(symbol);
		if (attr is null) {
			return false;
		}
		foreach (var arg in attr.NamedArguments) {
			if (arg.Key == IncludeBasePropertiesArgumentName && arg.Value.Value is bool b) {
				return b;
			}
		}
		return false;
	}

	/// <summary>
	/// 1 つの型シンボルに対するソースを生成する。
	/// インターフェースまたは抽象クラスはポリモーフィック DTO、
	/// 具象クラスは通常の DTO として生成する。
	/// </summary>
	private string GenerateForSymbol(INamedTypeSymbol modelSymbol, ResolverContext resolverCtx, List<DiagnosticInfo> diagnostics) {
		var modelFullName = modelSymbol.ToDisplayString(FullyQualifiedFormat);
		var dtoFullName = modelFullName + "ForJson";

		if (modelSymbol.TypeKind == Microsoft.CodeAnalysis.TypeKind.Interface
		 || modelSymbol.IsAbstract) {
			// ポリモーフィック DTO（インターフェース・抽象クラス）
			return this.BuildPolymorphicDto(modelSymbol, modelFullName, dtoFullName);
		}

		// 具象クラス用 DTO
		var inheritance = this.GetInheritance(modelSymbol);
		var props = this.GetProperties(modelSymbol, resolverCtx, diagnostics);
		return this.BuildConcreteDto(modelSymbol, modelFullName, dtoFullName, inheritance, props, diagnostics);
	}

	// --------------------------------------------------------
	// プロパティ解析ヘルパー
	// --------------------------------------------------------

	/// <summary>
	/// 継承元に DTO 生成対象の型が存在する場合、その型を返す。存在しない場合は null。
	/// </summary>
	private INamedTypeSymbol? GetInheritanceType(INamedTypeSymbol modelSymbol) {
		if (modelSymbol.TypeKind != Microsoft.CodeAnalysis.TypeKind.Class) {
			return null;
		}

		// 基底クラスチェーンを検索（object は除外）
		var baseType = modelSymbol.BaseType;
		while (baseType != null && baseType.SpecialType != SpecialType.System_Object) {
			if (this.IsDtoTarget(baseType)) {
				return baseType;
			}

			baseType = baseType.BaseType;
		}

		// 実装インターフェースを検索
		foreach (var iface in modelSymbol.AllInterfaces) {
			if (this.IsDtoTarget(iface)) {
				return iface;
			}
		}

		return null;
	}

	/// <summary>
	/// 継承元に DTO 生成対象の型が存在する場合、継承宣言文字列（<c>" : BaseForJson"</c> 等）を返す。
	/// 存在しない場合は空文字列を返す。
	/// </summary>
	private string GetInheritance(INamedTypeSymbol modelSymbol) {
		var inheritanceType = this.GetInheritanceType(modelSymbol);
		return inheritanceType is null
			? ""
			: $" : {inheritanceType.ToDisplayString(FullyQualifiedFormat)}ForJson";
	}

	/// <summary>
	/// モデル型の公開プロパティを列挙し、各プロパティに対して戦略チェーンを適用して
	/// <see cref="DtoPropertyInfo"/> のリストを返す。
	/// <c>[ExcludeProperty]</c> が付いたプロパティ、static プロパティ、インデクサーはスキップする。
	/// 属性で <c>IncludeBaseProperties = true</c> が指定されている場合は、基底クラスのプロパティも含める。
	/// </summary>
	/// <param name="modelSymbol">モデル型。</param>
	/// <param name="resolverCtx">戦略解決のコンテキスト。</param>
	/// <param name="diagnostics">診断の追加先。null の場合は診断を報告しない。</param>
	private List<DtoPropertyInfo> GetProperties(INamedTypeSymbol modelSymbol, ResolverContext resolverCtx, List<DiagnosticInfo>? diagnostics) {
		// 対象とする型（自分自身、オプトイン時は基底クラスも）を派生側から順に並べる
		var declaringTypes = new List<INamedTypeSymbol> { modelSymbol };
		if (this.GetIncludeBaseProperties(modelSymbol)) {
			var baseType = modelSymbol.BaseType;
			while (baseType != null && baseType.SpecialType != SpecialType.System_Object) {
				declaringTypes.Add(baseType);
				baseType = baseType.BaseType;
			}
		}

		// 派生側の宣言（override・new）を優先し、同名のプロパティは一度だけ扱う
		var seenNames = new HashSet<string>();
		var collected = new List<(int Level, IPropertySymbol Member)>();
		for (var level = 0; level < declaringTypes.Count; level++) {
			foreach (var member in declaringTypes[level].GetMembers().OfType<IPropertySymbol>()) {
				// 非公開プロパティ・static プロパティ・インデクサーはスキップ
				if (member.DeclaredAccessibility != Accessibility.Public || member.IsStatic || member.IsIndexer) {
					continue;
				}
				if (!seenNames.Add(member.Name)) {
					continue;
				}
				collected.Add((level, member));
			}
		}

		// 継承元の DTO（具象クラス）がすでに宣言しているプロパティは再宣言しない
		var declaredByBase = new Dictionary<string, string>();
		if (this.GetInheritanceType(modelSymbol) is { TypeKind: Microsoft.CodeAnalysis.TypeKind.Class, IsAbstract: false } concreteBase) {
			foreach (var baseProp in this.GetProperties(concreteBase, resolverCtx, null)) {
				declaredByBase[baseProp.RawName] = baseProp.Strategy.JsonPropertyType;
			}
		}

		var props = new List<DtoPropertyInfo>();

		// 基底クラスのプロパティから順に出力する（自分自身のみの場合は宣言順のまま）
		foreach (var (_, member) in collected.OrderByDescending(c => c.Level)) {
			// [ExcludeProperty] が付いたプロパティはスキップ
			if (member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == this.ExcludePropertyAttributeName)) {
				continue;
			}

			// getter が公開されていないプロパティは、保存時に値を読み取れないため対象外
			if (!HasPublicGetter(member)) {
				continue;
			}

			// [JsonConfigCreateScope] が付いているかどうかを記録
			var createScope = member.GetAttributes()
				.Any(a => a.AttributeClass?.ToDisplayString() == this.CreateScopePropertyAttributeName);

			// 戦略チェーンで最初に成功した戦略を採用
			AccessStrategy? strategy = null;
			foreach (var s in this.PropertyStrategies) {
				if (s.TryResolve(member, resolverCtx, out strategy) && strategy is not null) {
					break;
				}
			}
			if (strategy is null) {
				continue;
			}

			var isDeclaredByBase = declaredByBase.TryGetValue(member.Name, out var baseJsonType);
			var hidesBase = isDeclaredByBase && baseJsonType != strategy.JsonPropertyType;
			var info = new DtoPropertyInfo(member.Name, strategy, createScope) {
				Declare = !isDeclaredByBase || hidesBase,
				HidesBase = hidesBase,
				ElementIsDto = strategy.ElementType is INamedTypeSymbol elem && this.IsDtoTarget(elem),
			};
			if (strategy.Kind != AccessKind.Plain) {
				ApplyNullHandling(member, info, diagnostics);
			}
			props.Add(info);
		}

		return props;
	}

	/// <summary>
	/// コレクションやラッパー型のプロパティが null になりうる場合の扱いを決める。
	/// null 許容（<c>?</c> 付き）なのに new できない場合は警告を報告する。
	/// </summary>
	private static void ApplyNullHandling(IPropertySymbol member, DtoPropertyInfo info, List<DiagnosticInfo>? diagnostics) {
		if (member.Type.IsValueType) {
			// ImmutableArray は、初期化していない（default の）ときに要素を読み取れない
			if (info.Strategy.Immutable is not null
				&& member.Type.GetMembers("IsDefault").OfType<IPropertySymbol>().Any(p => p.Type.SpecialType == SpecialType.System_Boolean)) {
				info.NullCheckSuffix = ".IsDefault";
			}
			return;
		}

		var annotation = member.Type.NullableAnnotation;
		if (annotation == NullableAnnotation.NotAnnotated) {
			return;
		}

		info.NullCheckSuffix = " is null";

		// 空のコレクションから作り直せる場合は、null でも復元できる
		if (info.Strategy.Immutable?.EmptyExpr is not null) {
			return;
		}

		var canInstantiate = member.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false }
			&& member.Type is INamedTypeSymbol { TypeKind: Microsoft.CodeAnalysis.TypeKind.Class, IsAbstract: false } namedType
			&& namedType.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);

		if (canInstantiate) {
			info.NullHandling = NullHandlingKind.Instantiate;
			info.InstantiateTypeName = member.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(FullyQualifiedFormat);
		} else if (annotation == NullableAnnotation.Annotated) {
			info.NullHandling = NullHandlingKind.Skip;
			diagnostics?.Add(new DiagnosticInfo(
				GeneratorDiagnostics.NullableCollectionNotAssignable,
				LocationInfo.From(member),
				$"{member.ContainingType.Name}.{member.Name}"));
		}
	}

	/// <summary>
	/// C# のキーワードと同名の識別子を <c>@</c> でエスケープする。
	/// </summary>
	private static string EscapeIdentifier(string name) {
		return SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
	}

	// --------------------------------------------------------
	// コード生成：ポリモーフィック DTO
	// --------------------------------------------------------

	/// <summary>
	/// インターフェース・抽象クラス用のポリモーフィック DTO クラスを生成する。
	/// <c>CreateModelCore</c> は派生 DTO でオーバーライドされ、
	/// <c>CreateModel</c> は <c>$ref</c> の解決後に <c>CreateModelCore</c> を呼び出す。
	/// </summary>
	private string BuildPolymorphicDto(
		INamedTypeSymbol modelSymbol,
		string modelFullName,
		string dtoFullName) {

		var ns = modelSymbol.ContainingNamespace.IsGlobalNamespace
			? ""
			: modelSymbol.ContainingNamespace.ToDisplayString();
		var namespaceLine = string.IsNullOrWhiteSpace(ns) ? string.Empty : $"namespace {ns};";

		var accessibility = this.GetDtoAccessibility(modelSymbol);

		return
$@"// <auto-generated />
#nullable enable

{namespaceLine}
{accessibility} partial class {modelSymbol.Name}ForJson {{
	/// <summary>JSON 参照 ($id) 用 ID。</summary>
	public string? ___Id {{ get; set; }}

	/// <summary>JSON 参照 ($ref) 用参照文字列。</summary>
	public string? ___Ref {{ get; set; }}

	/// <summary>
	/// 派生型 DTO でオーバーライドし、モデルオブジェクトを復元する。
	/// 基底では常に例外をスローする。
	/// </summary>
	protected virtual {modelFullName} CreateModelCore(global::System.IServiceProvider sp, global::GenJsonConfig.ReferenceResolver resolver) {{
		throw new global::System.InvalidOperationException($""Unknown derived type: {{this.GetType().FullName}}"");
	}}

	/// <summary>
	/// JSON DTO からモデルオブジェクトを復元する。
	/// <c>$ref</c> が存在する場合は <paramref name=""resolver""/> で解決する。
	/// </summary>
	[return: global::System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(json))]
	public static {modelFullName}? CreateModel({dtoFullName}? json, global::System.IServiceProvider sp, global::GenJsonConfig.ReferenceResolver? resolver = null) {{
		if (json is null) return null;
		if (json.___Ref is {{ }} @ref)
			return resolver?.Resolve<{modelFullName}>(@ref, sp)
				?? throw new global::System.InvalidOperationException($""Reference not found: {{@ref}}"");
		resolver ??= new global::GenJsonConfig.ReferenceResolver();
		if (resolver.TryGetCreated<{modelFullName}>(json, json.___Id, out var created)) {{
			return created!;
		}}
		return json.CreateModelCore(sp, resolver);
	}}

	/// <summary>
	/// モデルオブジェクトから JSON DTO を生成する。
	/// 循環参照は <paramref name=""tracker""/> で検出し、<c>$ref</c> として出力する。
	/// </summary>
	[return: global::System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(model))]
	public static {dtoFullName}? CreateJson({modelFullName}? model, global::GenJsonConfig.ReferenceTracker? tracker = null) {{
		if (model is null) return null;
		tracker ??= new global::GenJsonConfig.ReferenceTracker();
		return global::GenJsonConfig.ForJsonConverterRegistry.CreateJson<{modelFullName}, {dtoFullName}>(model, tracker)!;
	}}
}}

{accessibility} partial class {modelSymbol.Name}ForJson : global::GenJsonConfig.IReferenceIndexable {{
	/// <summary>自身と配下の DTO のうち ___Id を持つものを登録する（前方参照の解決用）。</summary>
	public virtual void CollectReferences(global::GenJsonConfig.ReferenceResolver resolver) {{
		if (this.___Id is {{ }} id) {{
			resolver.IndexDto(id, this, static (dto, sp, r) => {dtoFullName}.CreateModel(({dtoFullName})dto, sp, r));
		}}
	}}
}}";
	}

	// --------------------------------------------------------
	// コード生成：具象クラス DTO
	// --------------------------------------------------------

	/// <summary>
	/// 具象クラス用の DTO クラスを生成する。
	/// <list type="bullet">
	///   <item>DTO プロパティ宣言</item>
	///   <item><c>CreateModel</c> または <c>CreateModelCore</c>（継承時）</item>
	///   <item><c>CreateJson</c></item>
	///   <item>派生型の場合は ModuleInitializer による <c>ForJsonConverterRegistry</c> への登録コード</item>
	///   <item>前方参照の解決用の <c>CollectReferences</c></item>
	/// </list>
	/// </summary>
	private string BuildConcreteDto(
		INamedTypeSymbol modelSymbol,
		string modelFullName,
		string dtoFullName,
		string inheritance,
		List<DtoPropertyInfo> props,
		List<DiagnosticInfo> diagnostics) {

		var ns = modelSymbol.ContainingNamespace.IsGlobalNamespace
			? ""
			: modelSymbol.ContainingNamespace.ToDisplayString();
		var namespaceLine = string.IsNullOrWhiteSpace(ns) ? string.Empty : $"namespace {ns};";

		// --- DTO プロパティ宣言 ---
		var propLinesBuilder = new StringBuilder();
		foreach (var p in props.Where(p => p.Declare)) {
			propLinesBuilder.AppendLine($"\t\tpublic {(p.HidesBase ? "new " : "")}{p.Strategy.JsonPropertyType} {p.Name} {{");
			propLinesBuilder.AppendLine("\t\t\tget;");
			propLinesBuilder.AppendLine("\t\t\tset;");
			propLinesBuilder.AppendLine("\t\t}");
			propLinesBuilder.AppendLine();
		}

		// --- CreateModel 本体（プロパティをモデルに反映する部分） ---
		var createModelBodyBuilder = new StringBuilder();
		foreach (var p in props) {
			var varName = "notNull" + p.RawName;
			var strategy = p.Strategy;
			var elemConvert = this.BuildElementToModelExpr(strategy.ElementType, p.CreateScope, "e");
			var skipWhenNull = p.NullHandling == NullHandlingKind.Skip ? $" && model.{p.Name} is not null" : "";
			createModelBodyBuilder.AppendLine($"\t\t\tif (json.{p.Name} is {{ }} {varName}{skipWhenNull}) {{");
			if (p.NullHandling == NullHandlingKind.Instantiate) {
				// null の場合は新しいインスタンスを代入してから値を反映する
				createModelBodyBuilder.AppendLine($"\t\t\t\tmodel.{p.Name} ??= new {p.InstantiateTypeName}();");
			}

			if (strategy.Immutable is not null) {
				// 不変コレクション: 要素を追加した新しいコレクションを代入
				AppendImmutableRestore(createModelBodyBuilder, p, member: $"model.{p.Name}", varName, elemConvert);
			} else if (strategy.Kind == AccessKind.Collection) {
				// 書き換え可能なコレクション型: Clear して foreach で Add
				createModelBodyBuilder.AppendLine($"\t\t\t\tmodel.{p.Name}.Clear();");
				createModelBodyBuilder.AppendLine($"\t\t\t\tforeach (var e in {varName}) {{");
				createModelBodyBuilder.AppendLine($"\t\t\t\t\tmodel.{p.Name}.Add({elemConvert});");
				createModelBodyBuilder.AppendLine("\t\t\t\t}");
			} else {
				// 単一値型（Plain / Wrapped）: 戦略の SetterStmt で代入
				var setterStmt = strategy.SetterStmt("model." + p.Name, elemConvert);
				createModelBodyBuilder.AppendLine($"\t\t\t\tvar e = {varName};");
				createModelBodyBuilder.AppendLine($"\t\t\t\t{setterStmt}");
			}
			createModelBodyBuilder.AppendLine("\t\t\t}");
			createModelBodyBuilder.AppendLine();
		}

		// --- CreateJson 本体（プロパティを DTO に変換する部分） ---
		var createJsonLinesBuilder = new StringBuilder();
		foreach (var p in props) {
			var strategy = p.Strategy;
			string jsonValueExpr;
			if (strategy.Kind == AccessKind.Collection) {
				// コレクション型: Select + ToArray で配列に変換
				jsonValueExpr = this.BuildCollectionToJsonExpr(strategy.ElementType, "model." + p.Name);
			} else {
				// 単一値型: 戦略の GetterExpr で値を取り出し、必要なら ForJson に変換
				var rawExpr = strategy.GetterExpr("model." + p.Name);
				jsonValueExpr = this.BuildElementToJsonExpr(strategy.ElementType, rawExpr);
			}
			if (p.NullCheckSuffix is not null) {
				// null になりうる場合は null をそのまま出力
				jsonValueExpr = $"model.{p.Name}{p.NullCheckSuffix} ? null : {jsonValueExpr}";
			}
			createJsonLinesBuilder.AppendLine($"\t\t\t{p.Name} = {jsonValueExpr},");
		}

		// --- $id / $ref メタデータプロパティ（継承元がない場合のみ自己宣言） ---
		var metadataProps = string.IsNullOrEmpty(inheritance)
			? "\t\t/// <summary>JSON 参照 ($id) 用 ID。</summary>\n"
			  + "\t\tpublic string? ___Id { get; set; }\n\n"
			  + "\t\t/// <summary>JSON 参照 ($ref) 用参照文字列。</summary>\n"
			  + "\t\tpublic string? ___Ref { get; set; }"
			: "";

		// --- 派生型の場合: ModuleInitializer で ForJsonConverterRegistry に登録するコード ---
		var registrationCode = this.BuildRegistrationCode(modelSymbol, modelFullName, dtoFullName, diagnostics);

		// --- CreateModel / CreateModelCore のシグネチャ決定 ---
		// ポリモーフィックな基底なし → public static CreateModel
		// ポリモーフィックな基底あり → protected override CreateModelCore
		var polymorphicBase = this.FindPolymorphicBaseType(modelSymbol);
		var startMethodModifiers = BuildCreateModelSignature(polymorphicBase, dtoFullName, modelFullName);
		var accessibility = this.GetDtoAccessibility(modelSymbol);

		// --- 全体を StringBuilder で組み立て ---
		var sb = new StringBuilder();
		sb.AppendLine("// <auto-generated />");
		sb.AppendLine("#nullable enable");
		sb.AppendLine();
		if (!string.IsNullOrEmpty(namespaceLine)) {
			sb.AppendLine(namespaceLine);
		}

		sb.AppendLine($"{accessibility} partial class {modelSymbol.Name}ForJson{inheritance} {{");
		sb.AppendLine(metadataProps);
		sb.AppendLine();
		sb.Append(propLinesBuilder);
		sb.AppendLine(startMethodModifiers);
		sb.AppendLine($"\t\tvar model = global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<{modelFullName}>(sp);");
		sb.AppendLine("\t\tif (json.___Id is { } id) resolver.Add(id, model);");
		sb.Append(createModelBodyBuilder);
		sb.AppendLine("\t\treturn model;");
		sb.AppendLine("\t}");
		sb.AppendLine();
		if (polymorphicBase is not null) {
			// 派生型を具体型のまま扱えるよう、自分の型を返す CreateModel を生成する
			var parentDtoFullName = inheritance.Substring(" : ".Length);
			sb.AppendLine("\t/// <summary>JSON DTO からこの型のモデルオブジェクトを復元する。</summary>");
			sb.AppendLine("\t[return: global::System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(json))]");
			sb.AppendLine($"\tpublic static {modelFullName}? CreateModel({dtoFullName}? json, global::System.IServiceProvider sp, global::GenJsonConfig.ReferenceResolver? resolver = null) {{");
			sb.AppendLine($"\t\treturn ({modelFullName}?){parentDtoFullName}.CreateModel(json, sp, resolver);");
			sb.AppendLine("\t}");
			sb.AppendLine();
		}
		sb.AppendLine("\t/// <summary>モデルオブジェクトから JSON DTO を生成する。循環参照は $ref として出力する。</summary>");
		sb.AppendLine("\t[return: global::System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(model))]");
		sb.AppendLine($"\tpublic static {dtoFullName}? CreateJson({modelFullName}? model, global::GenJsonConfig.ReferenceTracker? tracker = null) {{");
		sb.AppendLine("\t\tif (model is null) {");
		sb.AppendLine("\t\t\treturn null;");
		sb.AppendLine("\t\t}");
		sb.AppendLine("\t\ttracker ??= new global::GenJsonConfig.ReferenceTracker();");
		sb.AppendLine("\t\t// 既に追跡済みの場合は $ref のみの DTO を返して循環参照を防ぐ");
		sb.AppendLine("\t\tif (tracker.GetOrAddId(model) is { } id) {");
		sb.AppendLine($"\t\t\treturn new {dtoFullName} {{ ___Ref = id }};");
		sb.AppendLine("\t\t}");
		sb.AppendLine();
		sb.AppendLine("\t\treturn new() {");
		sb.AppendLine("\t\t\t___Id = tracker.GetId(model),");
		sb.Append(createJsonLinesBuilder);
		sb.AppendLine("\t\t};");
		sb.AppendLine("\t}");
		sb.AppendLine("}");
		if (!string.IsNullOrEmpty(registrationCode)) {
			sb.AppendLine(registrationCode);
		}
		sb.Append(BuildCollectReferencesCode(modelSymbol, accessibility, dtoFullName, inheritance, props));

		return sb.ToString();
	}

	/// <summary>
	/// 不変コレクションを復元するコード（要素を追加した新しいコレクションをプロパティに代入する）を出力する。
	/// 比較方法などの設定を引き継ぐため、モデルの値があれば、それを空にしたものから作る。
	/// </summary>
	/// <param name="sb">出力先。</param>
	/// <param name="property">対象のプロパティ。</param>
	/// <param name="member">モデル上のプロパティアクセス式。</param>
	/// <param name="itemsName">DTO の配列を保持する変数名。</param>
	/// <param name="elemConvert">DTO の要素 <c>e</c> をモデルの要素に変換する式。</param>
	private static void AppendImmutableRestore(StringBuilder sb, DtoPropertyInfo property, string member, string itemsName, string elemConvert) {
		var immutable = property.Strategy.Immutable!;
		var isDefaultable = property.NullCheckSuffix == ".IsDefault";
		string emptyExpr;
		if (immutable.EmptyExpr is null) {
			emptyExpr = $"{member}.Clear()";
		} else if (isDefaultable) {
			emptyExpr = immutable.EmptyExpr;
		} else {
			emptyExpr = $"({member}?.Clear() ?? {immutable.EmptyExpr})";
		}

		if (immutable.HasAddRange) {
			var elementTypeName = property.Strategy.ElementType.ToDisplayString(FullyQualifiedFormat);
			sb.AppendLine($"\t\t\t\tvar __items = new global::System.Collections.Generic.List<{elementTypeName}>({itemsName}.Length);");
			sb.AppendLine($"\t\t\t\tforeach (var e in {itemsName}) {{");
			sb.AppendLine($"\t\t\t\t\t__items.Add({elemConvert});");
			sb.AppendLine("\t\t\t\t}");
			sb.AppendLine($"\t\t\t\t{member} = {emptyExpr}.AddRange(__items);");
		} else {
			sb.AppendLine($"\t\t\t\tvar __items = {emptyExpr};");
			sb.AppendLine($"\t\t\t\tforeach (var e in {itemsName}) {{");
			sb.AppendLine($"\t\t\t\t\t__items = __items.Add({elemConvert});");
			sb.AppendLine("\t\t\t\t}");
			sb.AppendLine($"\t\t\t\t{member} = __items;");
		}
	}

	/// <summary>
	/// 前方参照の解決用に、<c>___Id</c> を持つ DTO を登録する <c>CollectReferences</c> を生成する。
	/// </summary>
	private static string BuildCollectReferencesCode(
		INamedTypeSymbol modelSymbol,
		string accessibility,
		string dtoFullName,
		string inheritance,
		List<DtoPropertyInfo> props) {

		var sb = new StringBuilder();
		sb.AppendLine();
		if (string.IsNullOrEmpty(inheritance)) {
			sb.AppendLine($"{accessibility} partial class {modelSymbol.Name}ForJson : global::GenJsonConfig.IReferenceIndexable {{");
			sb.AppendLine("\t/// <summary>自身と配下の DTO のうち ___Id を持つものを登録する（前方参照の解決用）。</summary>");
			sb.AppendLine("\tpublic virtual void CollectReferences(global::GenJsonConfig.ReferenceResolver resolver) {");
		} else {
			sb.AppendLine($"{accessibility} partial class {modelSymbol.Name}ForJson {{");
			sb.AppendLine("\t/// <summary>自身と配下の DTO のうち ___Id を持つものを登録する（前方参照の解決用）。</summary>");
			sb.AppendLine("\tpublic override void CollectReferences(global::GenJsonConfig.ReferenceResolver resolver) {");
		}
		sb.AppendLine($"\t\tif (this.___Id is {{ }} id && !resolver.IndexDto(id, this, static (dto, sp, r) => {dtoFullName}.CreateModel(({dtoFullName})dto, sp, r))) {{");
		sb.AppendLine("\t\t\treturn;");
		sb.AppendLine("\t\t}");
		foreach (var p in props.Where(p => p.ElementIsDto)) {
			if (p.Strategy.Kind == AccessKind.Collection) {
				sb.AppendLine($"\t\tif (this.{p.Name} is {{ }} __items{p.RawName}) {{");
				sb.AppendLine($"\t\t\tforeach (var __item in __items{p.RawName}) {{");
				sb.AppendLine("\t\t\t\t__item?.CollectReferences(resolver);");
				sb.AppendLine("\t\t\t}");
				sb.AppendLine("\t\t}");
			} else {
				sb.AppendLine($"\t\tthis.{p.Name}?.CollectReferences(resolver);");
			}
		}
		sb.AppendLine("\t}");
		sb.AppendLine("}");
		return sb.ToString();
	}

	/// <summary>
	/// <c>CreateModel</c> または <c>CreateModelCore</c> のシグネチャ文字列を組み立てる。
	/// </summary>
	/// <param name="polymorphicBase">ポリモーフィックな基底型の完全修飾名。ない場合は null。</param>
	/// <param name="dtoFullName">DTO の完全修飾名。</param>
	/// <param name="modelFullName">モデルの完全修飾名。</param>
	private static string BuildCreateModelSignature(
		string? polymorphicBase,
		string dtoFullName,
		string modelFullName) {

		if (polymorphicBase is null) {
			// ポリモーフィックな基底を持たない具象クラス: public static CreateModel(json, sp, resolver?)
			return
$@"	/// <summary>JSON DTO からモデルオブジェクトを復元する。</summary>
	[return: global::System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(json))]
	public static {modelFullName}? CreateModel({dtoFullName}? json, global::System.IServiceProvider sp, global::GenJsonConfig.ReferenceResolver? resolver = null) {{
		if(json is null){{
			return null;
		}}
		if (json.___Ref is {{ }} @ref)
			return resolver?.Resolve<{modelFullName}>(@ref, sp)
				?? throw new global::System.InvalidOperationException($""Reference not found: {{@ref}}"");
		resolver ??= new global::GenJsonConfig.ReferenceResolver();
		if (resolver.TryGetCreated<{modelFullName}>(json, json.___Id, out var created)) {{
			return created!;
		}}
";
		} else {
			// 派生クラス: protected override CreateModelCore(sp, resolver)
			return
$@"	/// <summary>基底型の CreateModelCore をオーバーライドし、この型のモデルを復元する。</summary>
	protected override {polymorphicBase} CreateModelCore(global::System.IServiceProvider sp, global::GenJsonConfig.ReferenceResolver resolver) {{
		var json = this;
";
		}
	}

	/// <summary>
	/// 派生型の場合に <c>ForJsonConverterRegistry</c> へ登録する
	/// <c>ModuleInitializer</c> コードを生成する。
	/// 派生型でなければ空文字列を返す。
	/// ポリモーフィックな基底を複数持つ場合は、最初の 1 つにだけ登録し、警告を報告する。
	/// </summary>
	private string BuildRegistrationCode(
		INamedTypeSymbol modelSymbol,
		string modelFullName,
		string dtoFullName,
		List<DiagnosticInfo> diagnostics) {

		var discriminator = this.GetDiscriminator(modelSymbol);
		if (discriminator is null) {
			return "";
		}

		var baseTypeFullName = this.FindPolymorphicBaseType(modelSymbol);
		if (baseTypeFullName is null) {
			return "";
		}

		// DTO は単一継承のため、2 つ目以降の基底型には登録できない
		var otherBases = this.GetPolymorphicBaseTypes(modelSymbol)
			.Select(b => b.ToDisplayString(FullyQualifiedFormat))
			.Where(name => name != baseTypeFullName)
			.Distinct()
			.ToArray();
		if (otherBases.Length > 0) {
			diagnostics.Add(new DiagnosticInfo(
				GeneratorDiagnostics.MultiplePolymorphicBases,
				LocationInfo.From(modelSymbol),
				modelSymbol.ToDisplayString(),
				baseTypeFullName,
				string.Join(", ", otherBases)));
		}

		return
$@"
/// <summary>
/// <c>[ModuleInitializer]</c> で <c>ForJsonConverterRegistry</c> に派生型 DTO を登録する。
/// 自動生成コード。手動で呼び出す必要はない。
/// </summary>
internal static partial class {modelSymbol.Name}ForJsonRuntimeRegistration {{
	[global::System.Runtime.CompilerServices.ModuleInitializer]
	public static void Register() {{
		global::GenJsonConfig.ForJsonConverterRegistry.Register<
			{baseTypeFullName},
			{baseTypeFullName}ForJson,
			{modelFullName},
			{dtoFullName}>({SymbolDisplay.FormatLiteral(discriminator, quote: true)}, (m, t) => {modelSymbol.Name}ForJson.CreateJson(m, t));
	}}
}}";
	}

	// --------------------------------------------------------
	// 式生成ヘルパー
	// --------------------------------------------------------

	/// <summary>
	/// JSON DTO の単一要素値をモデルに変換する式を返す。
	/// 要素型が DTO 生成対象の場合は対応する <c>ForJson.CreateModel</c> を呼び出す式を生成する。
	/// </summary>
	/// <param name="elementType">要素の型シンボル。</param>
	/// <param name="createScope">子を独立した DI スコープで生成するかどうか。</param>
	/// <param name="inputExpr">変換対象の値式（例: <c>"e"</c>）。</param>
	private string BuildElementToModelExpr(ITypeSymbol elementType, bool createScope, string inputExpr) {
		if (elementType is INamedTypeSymbol elemNamed && this.IsDtoTarget(elemNamed)) {
			var dtoTypeFqn = elemNamed.ToDisplayString(FullyQualifiedFormat).TrimEnd('?') + "ForJson";
			if (createScope) {
				// [JsonConfigCreateScope] が付いている場合は子 DI スコープを生成してモデル復元する。
				// 作成したスコープは resolver に記録し、呼び出し側でまとめて Dispose できるようにする。
				return $"{dtoTypeFqn}.CreateModel({inputExpr}, "
					 + "resolver.TrackScope(global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(sp)).ServiceProvider, resolver)";
			}
			return $"{dtoTypeFqn}.CreateModel({inputExpr}, sp, resolver)";
		}

		// DTO 生成対象でなければそのまま返す（プリミティブ等）
		return inputExpr;
	}

	/// <summary>
	/// モデルの単一要素値を JSON DTO に変換する式を返す。
	/// 要素型が DTO 生成対象の場合は対応する <c>ForJson.CreateJson</c> を呼び出す式を生成する。
	/// </summary>
	/// <param name="elementType">要素の型シンボル。</param>
	/// <param name="rawExpr">変換対象の値式（例: <c>"model.Prop.Value"</c>）。</param>
	private string BuildElementToJsonExpr(ITypeSymbol elementType, string rawExpr) {
		if (elementType is INamedTypeSymbol elemNamed && this.IsDtoTarget(elemNamed)) {
			var dtoTypeFqn = elemNamed.ToDisplayString(FullyQualifiedFormat).TrimEnd('?') + "ForJson";
			return $"{dtoTypeFqn}.CreateJson({rawExpr}, tracker)";
		}

		return rawExpr;
	}

	/// <summary>
	/// モデルのコレクションプロパティ全体を JSON DTO の配列に変換する式を返す。
	/// 要素型が DTO 生成対象の場合は各要素を <c>ForJson.CreateJson</c> で変換した後に <c>ToArray</c> する式を生成する。
	/// </summary>
	/// <param name="elementType">コレクションの要素型シンボル。</param>
	/// <param name="propExpr">コレクションプロパティのアクセス式（例: <c>"model.Items"</c>）。</param>
	private string BuildCollectionToJsonExpr(ITypeSymbol elementType, string propExpr) {
		if (elementType is INamedTypeSymbol elemNamed && this.IsDtoTarget(elemNamed)) {
			var dtoTypeFqn = elemNamed.ToDisplayString(FullyQualifiedFormat).TrimEnd('?') + "ForJson";
			return $"global::System.Linq.Enumerable.ToArray("
				 + $"global::System.Linq.Enumerable.Select({propExpr}, x => {dtoTypeFqn}.CreateJson(x, tracker)))";
		}

		// 要素が DTO 対象でなければ単純に ToArray
		return $"global::System.Linq.Enumerable.ToArray({propExpr})";
	}
}