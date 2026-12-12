using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace GenJsonConfig.Generators;

/// <summary>
/// ジェネレータが使用するラッパー型の登録情報。
/// オープンジェネリックの wrapper 型と adapter 型の対を保持する。
/// </summary>
internal sealed class WrapperEntry {
	/// <summary>
	/// ラッパー型のオープンジェネリック定義（OriginalDefinition で比較する）。
	/// </summary>
	public INamedTypeSymbol WrapperSymbol {
		get;
	}

	/// <summary>
	/// <c>IJsonConfigWrapper&lt;TWrapper, TInner&gt;</c> を実装したアダプター型のオープンジェネリック定義。
	/// </summary>
	public INamedTypeSymbol AdapterSymbol {
		get;
	}

	/// <summary>アセンブリ属性から登録されたエントリを作成する。</summary>
	/// <param name="wrapperSymbol">ラッパー型のオープンジェネリック定義。</param>
	/// <param name="adapterSymbol">アダプター型のオープンジェネリック定義。</param>
	public WrapperEntry(INamedTypeSymbol wrapperSymbol, INamedTypeSymbol adapterSymbol) {
		this.WrapperSymbol = wrapperSymbol;
		this.AdapterSymbol = adapterSymbol;
	}
}

/// <summary>
/// ラッパー型登録の管理クラス。
/// アセンブリ属性 [RegisterJsonConfigWrapper] による登録（自アセンブリと参照アセンブリ）を収集する。
/// 組み込みのラッパー型はなく、ReactiveProperty なども利用側で登録する。
/// </summary>
internal sealed class WrapperRegistry {
	/// <summary>登録属性の完全修飾名。</summary>
	private static readonly string RegisterWrapperAttributeFqn = "GenJsonConfig.Attributes.RegisterJsonConfigWrapperAttribute";

	/// <summary>登録済みのエントリ。</summary>
	private readonly List<WrapperEntry> _entries;

	/// <summary>
	/// <see cref="WrapperRegistry"/> を初期化する。
	/// </summary>
	private WrapperRegistry(List<WrapperEntry> entries) {
		this._entries = entries;
	}

	/// <summary>
	/// コンパイル情報から WrapperRegistry を構築する。
	/// アセンブリ属性による登録を収集する。
	/// </summary>
	public static WrapperRegistry Build(Compilation compilation) {
		var entries = new List<WrapperEntry>();

		// アセンブリ属性から登録を収集（自アセンブリ + 参照アセンブリ）
		CollectFromAssembly(compilation.Assembly, entries);
		foreach (var refAsm in compilation.SourceModule.ReferencedAssemblySymbols) {
			CollectFromAssembly(refAsm, entries);
		}

		return new WrapperRegistry(entries);
	}

	/// <summary>
	/// 1 つのアセンブリに付いた登録属性を収集する。
	/// </summary>
	private static void CollectFromAssembly(IAssemblySymbol assembly, List<WrapperEntry> entries) {
		foreach (var attr in assembly.GetAttributes()) {
			if (attr.AttributeClass?.ToDisplayString() != RegisterWrapperAttributeFqn) {
				continue;
			}
			if (attr.ConstructorArguments.Length != 2) {
				continue;
			}
			if (attr.ConstructorArguments[0].Value is not INamedTypeSymbol wrapperTypeArg || attr.ConstructorArguments[1].Value is not INamedTypeSymbol adapterTypeArg) {
				continue;
			}

			// OriginalDefinition = オープンジェネリック定義
			entries.Add(new WrapperEntry(wrapperTypeArg.OriginalDefinition, adapterTypeArg.OriginalDefinition));
		}
	}

	/// <summary>
	/// 指定した型シンボルに対するラッパーエントリを返す。
	/// 型のオープンジェネリック定義が登録済みのラッパー型と一致するものを探す。
	/// </summary>
	public bool TryGetEntry(INamedTypeSymbol typeSymbol, out WrapperEntry? entry) {
		foreach (var e in this._entries) {
			if (SymbolEqualityComparer.Default.Equals(typeSymbol.OriginalDefinition, e.WrapperSymbol)) {
				entry = e;
				return true;
			}
		}

		entry = null;
		return false;
	}
}