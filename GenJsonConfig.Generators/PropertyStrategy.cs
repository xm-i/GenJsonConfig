using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace GenJsonConfig.Generators;

/// <summary>
/// プロパティのアクセス戦略の種類。
/// </summary>
internal enum AccessKind {
	/// <summary>通常のプロパティ（public setter への直接代入）。</summary>
	Plain,
	/// <summary>ラッパー型（ReactiveProperty 等）。</summary>
	Wrapped,
	/// <summary>コレクション型（IEnumerable&lt;T&gt; + Clear/Add）。</summary>
	Collection,
}

/// <summary>
/// プロパティ 1 件のコード生成に必要なアクセス戦略。
/// getter / setter の生成はデリゲートで表現し、変数名等の文脈依存を排除する。
/// </summary>
internal sealed class AccessStrategy {
	/// <summary>アクセスの種類。</summary>
	public AccessKind Kind {
		get;
	}

	/// <summary>
	/// 値を保持する要素の型シンボル。
	/// ラッパーの場合はラップされた型、コレクションの場合は要素型、Plain の場合はプロパティ型。
	/// </summary>
	public ITypeSymbol ElementType {
		get;
	}

	/// <summary>
	/// DTO 側プロパティの型名（例: "string?", "int[]?", "global::Ns.ChildForJson?"）。
	/// </summary>
	public string JsonPropertyType {
		get;
	}

	/// <summary>
	/// model→json 方向の getter 式。
	/// 引数: propExpr = モデル上のプロパティアクセス式（例: "model.Prop"）。
	/// 戻り値: 値を取り出す式（例: "model.Prop.Value"）。
	/// </summary>
	public Func<string, string> GetterExpr {
		get;
	}

	/// <summary>
	/// json→model 方向の setter 文。
	/// 引数: propExpr = モデル上のプロパティアクセス式、valueExpr = セットする値の式。
	/// 戻り値: 代入文（セミコロン付き）または Clear+foreach ブロック文字列。
	/// </summary>
	public Func<string, string, string> SetterStmt {
		get;
	}

	/// <summary>
	/// <see cref="AccessStrategy"/> を初期化する。
	/// </summary>
	/// <param name="kind">アクセスの種類。</param>
	/// <param name="elementType">値を保持する要素の型シンボル。</param>
	/// <param name="jsonPropertyType">DTO 側プロパティの型名。</param>
	/// <param name="getterExpr">model→json 方向の getter 式を作る関数。</param>
	/// <param name="setterStmt">json→model 方向の setter 文を作る関数。</param>
	public AccessStrategy(
		AccessKind kind,
		ITypeSymbol elementType,
		string jsonPropertyType,
		Func<string, string> getterExpr,
		Func<string, string, string> setterStmt) {
		this.Kind = kind;
		this.ElementType = elementType;
		this.JsonPropertyType = jsonPropertyType;
		this.GetterExpr = getterExpr;
		this.SetterStmt = setterStmt;
	}
}

/// <summary>
/// 戦略解決のためのコンテキスト情報。
/// </summary>
internal sealed class ResolverContext {
	/// <summary>ラッパー型の登録情報。</summary>
	public WrapperRegistry WrapperRegistry {
		get;
	}

	/// <summary>型が DTO 生成対象（属性付きで、かつ対応している型）かどうかを判定する関数。</summary>
	public Func<INamedTypeSymbol, bool> HasGenerateJsonDtoAttribute {
		get;
	}

	/// <summary>生成コードに埋め込む型名のフォーマット。</summary>
	public SymbolDisplayFormat FullyQualifiedFormat {
		get;
	}

	/// <summary>型の変換可否の判定に使うコンパイル。</summary>
	public Compilation Compilation {
		get;
	}

	/// <summary>
	/// <see cref="ResolverContext"/> を初期化する。
	/// </summary>
	public ResolverContext(
		WrapperRegistry wrapperRegistry,
		Func<INamedTypeSymbol, bool> hasGenerateJsonDtoAttribute,
		SymbolDisplayFormat fullyQualifiedFormat,
		Compilation compilation) {
		this.WrapperRegistry = wrapperRegistry;
		this.HasGenerateJsonDtoAttribute = hasGenerateJsonDtoAttribute;
		this.FullyQualifiedFormat = fullyQualifiedFormat;
		this.Compilation = compilation;
	}
}

/// <summary>
/// プロパティアクセス戦略のインターフェース。
/// </summary>
internal interface IPropertyStrategy {
	/// <summary>
	/// 指定プロパティに対して戦略を解決を試みる。
	/// </summary>
	/// <returns>解決できた場合は true。</returns>
	public bool TryResolve(IPropertySymbol prop, ResolverContext ctx, out AccessStrategy? strategy);
}

/// <summary>
/// ラッパー型（WrapperRegistry に登録されたもの）に対する戦略。
/// ReactiveProperty 等のオープンジェネリックラッパーを対象とする。
/// </summary>
internal sealed class WrapperPropertyStrategy : IPropertyStrategy {
	/// <inheritdoc />
	public bool TryResolve(IPropertySymbol prop, ResolverContext ctx, out AccessStrategy? strategy) {
		strategy = null;
		if (prop.Type is not INamedTypeSymbol nts) {
			return false;
		}
		if (!nts.IsGenericType || nts.TypeArguments.Length != 1) {
			return false;
		}
		if (!ctx.WrapperRegistry.TryGetEntry(nts, out var entry) || entry is null) {
			return false;
		}

		var innerType = nts.TypeArguments[0];
		string jsonPropType;
		string innerDisplay;

		if (innerType is INamedTypeSymbol innerNamed && ctx.HasGenerateJsonDtoAttribute(innerNamed)) {
			var d = innerNamed.ToDisplayString(ctx.FullyQualifiedFormat).TrimEnd('?');
			innerDisplay = d;
			jsonPropType = d + "ForJson?";
		} else {
			innerDisplay = innerType.ToDisplayString(ctx.FullyQualifiedFormat);
			jsonPropType = MakeNullable(innerDisplay);
		}

		// アダプターをクローズドジェネリックに構築し、アダプター経由でアクセスする。
		// アダプターはステートレスな前提のため、アクセスのたびに new する。
		var adapterFqn = entry.AdapterSymbol.Construct(innerType).ToDisplayString(ctx.FullyQualifiedFormat);
		Func<string, string> getter = propExpr => $"new {adapterFqn}().Get({propExpr})";
		Func<string, string, string> setter = (propExpr, valExpr) => $"new {adapterFqn}().Set({propExpr}, {valExpr});";

		strategy = new AccessStrategy(
			AccessKind.Wrapped,
			innerType,
			jsonPropType,
			getter,
			setter
		);
		return true;
	}

	/// <summary>
	/// 型名に null 許容の <c>?</c> を付ける（すでに付いている場合はそのまま）。
	/// </summary>
	private static string MakeNullable(string typeName) {
		return typeName.EndsWith("?") ? typeName : typeName + "?";
	}
}

/// <summary>
/// コレクション型（IEnumerable&lt;T&gt; + Add + Clear を持つ）に対する戦略。
/// ObservableList 等の任意のコレクション型を対象とする。
/// </summary>
internal sealed class CollectionPropertyStrategy : IPropertyStrategy {
	/// <inheritdoc />
	public bool TryResolve(IPropertySymbol prop, ResolverContext ctx, out AccessStrategy? strategy) {
		strategy = null;
		if (prop.Type is not INamedTypeSymbol nts) {
			return false;
		}
		// string は除外
		if (nts.SpecialType == SpecialType.System_String) {
			return false;
		}

		if (!TryGetCollectionElementType(nts, out var elementType) || elementType is null) {
			return false;
		}

		// Add / Clear メソッドが存在するか確認
		if (!HasAddAndClear(nts, elementType, ctx.Compilation)) {
			return false;
		}

		string jsonItemType;
		if (elementType is INamedTypeSymbol elemNamed && ctx.HasGenerateJsonDtoAttribute(elemNamed)) {
			var d = elemNamed.ToDisplayString(ctx.FullyQualifiedFormat).TrimEnd('?');
			// 要素が null 許容（例: ObservableList<Child?>）の場合は DTO 要素も null 許容にする
			jsonItemType = d + "ForJson" + (elementType.NullableAnnotation == NullableAnnotation.Annotated ? "?" : "");
		} else {
			jsonItemType = elementType.ToDisplayString(ctx.FullyQualifiedFormat);
		}

		var jsonPropType = jsonItemType + "[]?";

		// getter: ToArray (or Select+ToArray for ForJson elements)
		Func<string, string> getter = propExpr => $"global::System.Linq.Enumerable.ToArray({propExpr})";

		// setter: Clear + foreach Add
		Func<string, string, string> setter = (propExpr, arrExpr) =>
			$$"""{{propExpr}}.Clear(); foreach (var __e in {{arrExpr}}) { {{propExpr}}.Add(__e); }""";

		strategy = new AccessStrategy(
			AccessKind.Collection,
			elementType,
			jsonPropType,
			getter,
			setter
		);
		return true;
	}

	internal static bool TryGetCollectionElementType(INamedTypeSymbol type, out ITypeSymbol? elementType) {
		foreach (var iface in type.AllInterfaces) {
			if (iface.IsGenericType &&
				iface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T) {
				elementType = iface.TypeArguments[0];
				return true;
			}
		}
		// 型自体が IEnumerable<T> の場合
		if (type.IsGenericType &&
			type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T) {
			elementType = type.TypeArguments[0];
			return true;
		}
		elementType = null;
		return false;
	}

	/// <summary>
	/// コレクションとして復元できる（引数なしの <c>Clear</c> と、要素を渡せる引数 1 つの <c>Add</c> を呼び出せる）かどうかを判定する。
	/// クラスの場合は、基底クラスを含む public なインスタンスメソッドだけを対象にする
	/// （<c>Dictionary</c> のような明示的インターフェース実装の <c>Add</c> は呼び出せないため除外する）。
	/// インターフェースの場合は、継承元のインターフェースのメンバーも対象にする。
	/// </summary>
	private static bool HasAddAndClear(INamedTypeSymbol type, ITypeSymbol elementType, Compilation compilation) {
		IEnumerable<INamedTypeSymbol> candidates;
		if (type.TypeKind == TypeKind.Interface) {
			candidates = new[] { type }.Concat(type.AllInterfaces);
		} else {
			candidates = GetSelfAndBaseTypes(type);
		}

		var hasAdd = false;
		var hasClear = false;
		foreach (var candidate in candidates) {
			foreach (var member in candidate.GetMembers()) {
				if (member is not IMethodSymbol { MethodKind: MethodKind.Ordinary, IsStatic: false, DeclaredAccessibility: Accessibility.Public } method) {
					continue;
				}
				if (method.Name == "Clear" && method.Parameters.Length == 0) {
					hasClear = true;
				} else if (method.Name == "Add"
					&& method.Parameters.Length == 1
					&& compilation.ClassifyCommonConversion(elementType, method.Parameters[0].Type).IsImplicit) {
					hasAdd = true;
				}
			}
		}

		return hasAdd && hasClear;
	}

	/// <summary>
	/// 型自身と基底クラスを順に列挙する。
	/// </summary>
	private static IEnumerable<INamedTypeSymbol> GetSelfAndBaseTypes(INamedTypeSymbol type) {
		for (var current = type; current is not null; current = current.BaseType) {
			yield return current;
		}
	}
}

/// <summary>
/// 通常のプロパティ（public setter を持つ）に対する戦略。
/// </summary>
internal sealed class PlainPropertyStrategy : IPropertyStrategy {
	/// <inheritdoc />
	public bool TryResolve(IPropertySymbol prop, ResolverContext ctx, out AccessStrategy? strategy) {
		strategy = null;
		// public setter が必要（init 専用の setter は生成後に代入できないため対象外）
		if (prop.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false }) {
			return false;
		}

		var typeSymbol = prop.Type;
		var display = typeSymbol.ToDisplayString(ctx.FullyQualifiedFormat);

		string jsonPropType;
		if (typeSymbol is INamedTypeSymbol nts && ctx.HasGenerateJsonDtoAttribute(nts)) {
			var nonNull = display.TrimEnd('?');
			jsonPropType = nonNull + "ForJson?";
		} else {
			jsonPropType = display.EndsWith("?") ? display : display + "?";
		}

		strategy = new AccessStrategy(
			AccessKind.Plain,
			typeSymbol,
			jsonPropType,
			propExpr => propExpr,
			(propExpr, valExpr) => $"{propExpr} = {valExpr};"
		);
		return true;
	}
}