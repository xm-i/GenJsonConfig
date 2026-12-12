using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace GenJsonConfig.Generators;

/// <summary>
/// インクリメンタルパイプラインで受け渡すための、値の等価性で比較できる配列。
/// <see cref="System.Collections.Immutable.ImmutableArray{T}"/> は参照で比較されるため、キャッシュが効くようにこちらを使う。
/// </summary>
/// <typeparam name="T">要素の型。</typeparam>
internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IEnumerable<T>
	where T : IEquatable<T> {
	/// <summary>内部の配列。</summary>
	private readonly T[]? _items;

	/// <summary>
	/// 指定した要素で <see cref="EquatableArray{T}"/> を初期化する。
	/// </summary>
	/// <param name="items">要素。</param>
	public EquatableArray(IEnumerable<T> items) {
		this._items = items.ToArray();
	}

	/// <summary>要素数。</summary>
	public int Count {
		get {
			return this._items?.Length ?? 0;
		}
	}

	/// <summary>
	/// 要素を順に比較して等しいかどうかを返す。
	/// </summary>
	public bool Equals(EquatableArray<T> other) {
		var a = this._items ?? Array.Empty<T>();
		var b = other._items ?? Array.Empty<T>();
		return a.SequenceEqual(b);
	}

	/// <inheritdoc />
	public override bool Equals(object? obj) {
		return obj is EquatableArray<T> other && this.Equals(other);
	}

	/// <inheritdoc />
	public override int GetHashCode() {
		unchecked {
			var hash = 17;
			foreach (var item in this._items ?? Array.Empty<T>()) {
				hash = (hash * 31) + (item?.GetHashCode() ?? 0);
			}
			return hash;
		}
	}

	/// <inheritdoc />
	public IEnumerator<T> GetEnumerator() {
		return ((IEnumerable<T>)(this._items ?? Array.Empty<T>())).GetEnumerator();
	}

	/// <inheritdoc />
	IEnumerator IEnumerable.GetEnumerator() {
		return this.GetEnumerator();
	}
}

/// <summary>
/// パイプラインで受け渡すための、シンボルに依存しない位置情報。
/// </summary>
internal sealed class LocationInfo : IEquatable<LocationInfo> {
	/// <summary>ファイルパス。</summary>
	public string FilePath {
		get;
	}

	/// <summary>ファイル内の範囲。</summary>
	public TextSpan Span {
		get;
	}

	/// <summary>行・列での範囲。</summary>
	public LinePositionSpan LineSpan {
		get;
	}

	/// <summary>
	/// <see cref="LocationInfo"/> を初期化する。
	/// </summary>
	public LocationInfo(string filePath, TextSpan span, LinePositionSpan lineSpan) {
		this.FilePath = filePath;
		this.Span = span;
		this.LineSpan = lineSpan;
	}

	/// <summary>
	/// シンボルの最初の宣言位置から <see cref="LocationInfo"/> を作成する。ソース上にない場合は null。
	/// </summary>
	public static LocationInfo? From(ISymbol symbol) {
		var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
		if (location?.SourceTree is null) {
			return null;
		}
		return new LocationInfo(location.SourceTree.FilePath, location.SourceSpan, location.GetLineSpan().Span);
	}

	/// <summary>
	/// Roslyn の <see cref="Location"/> に変換する。
	/// </summary>
	public Location ToLocation() {
		return Location.Create(this.FilePath, this.Span, this.LineSpan);
	}

	/// <inheritdoc />
	public bool Equals(LocationInfo? other) {
		return other is not null
			&& this.FilePath == other.FilePath
			&& this.Span == other.Span
			&& this.LineSpan == other.LineSpan;
	}

	/// <inheritdoc />
	public override bool Equals(object? obj) {
		return this.Equals(obj as LocationInfo);
	}

	/// <inheritdoc />
	public override int GetHashCode() {
		unchecked {
			return (this.FilePath.GetHashCode() * 31) + this.Span.GetHashCode();
		}
	}
}

/// <summary>
/// パイプラインで受け渡すための、シンボルに依存しない診断情報。
/// </summary>
internal sealed class DiagnosticInfo : IEquatable<DiagnosticInfo> {
	/// <summary>診断の定義。</summary>
	public DiagnosticDescriptor Descriptor {
		get;
	}

	/// <summary>発生位置。不明な場合は null。</summary>
	public LocationInfo? Location {
		get;
	}

	/// <summary>メッセージの書式引数。</summary>
	public EquatableArray<string> MessageArgs {
		get;
	}

	/// <summary>
	/// <see cref="DiagnosticInfo"/> を初期化する。
	/// </summary>
	public DiagnosticInfo(DiagnosticDescriptor descriptor, LocationInfo? location, params string[] messageArgs) {
		this.Descriptor = descriptor;
		this.Location = location;
		this.MessageArgs = new EquatableArray<string>(messageArgs);
	}

	/// <summary>
	/// Roslyn の <see cref="Diagnostic"/> に変換する。
	/// </summary>
	public Diagnostic ToDiagnostic() {
		return Diagnostic.Create(
			this.Descriptor,
			this.Location?.ToLocation() ?? Microsoft.CodeAnalysis.Location.None,
			this.MessageArgs.Cast<object>().ToArray());
	}

	/// <inheritdoc />
	public bool Equals(DiagnosticInfo? other) {
		return other is not null
			&& this.Descriptor.Id == other.Descriptor.Id
			&& Equals(this.Location, other.Location)
			&& this.MessageArgs.Equals(other.MessageArgs);
	}

	/// <inheritdoc />
	public override bool Equals(object? obj) {
		return this.Equals(obj as DiagnosticInfo);
	}

	/// <inheritdoc />
	public override int GetHashCode() {
		unchecked {
			return (this.Descriptor.Id.GetHashCode() * 31) + this.MessageArgs.GetHashCode();
		}
	}
}

/// <summary>
/// 1 つの対象型に対する生成結果。パイプラインのキャッシュが効くよう、文字列のみで構成する。
/// </summary>
internal sealed class TypeOutput : IEquatable<TypeOutput> {
	/// <summary>DTO の型名（例: <c>MySettingsForJson</c>）。</summary>
	public string DtoName {
		get;
	}

	/// <summary>名前空間（グローバル名前空間の場合は空文字列）。</summary>
	public string Namespace {
		get;
	}

	/// <summary>生成したソース。生成しない場合は null。</summary>
	public string? Source {
		get;
	}

	/// <summary>この型について報告する診断。</summary>
	public EquatableArray<DiagnosticInfo> Diagnostics {
		get;
	}

	/// <summary>
	/// <see cref="TypeOutput"/> を初期化する。
	/// </summary>
	public TypeOutput(string dtoName, string @namespace, string? source, IEnumerable<DiagnosticInfo> diagnostics) {
		this.DtoName = dtoName;
		this.Namespace = @namespace;
		this.Source = source;
		this.Diagnostics = new EquatableArray<DiagnosticInfo>(diagnostics);
	}

	/// <inheritdoc />
	public bool Equals(TypeOutput? other) {
		return other is not null
			&& this.DtoName == other.DtoName
			&& this.Namespace == other.Namespace
			&& this.Source == other.Source
			&& this.Diagnostics.Equals(other.Diagnostics);
	}

	/// <inheritdoc />
	public override bool Equals(object? obj) {
		return this.Equals(obj as TypeOutput);
	}

	/// <inheritdoc />
	public override int GetHashCode() {
		unchecked {
			return (((this.DtoName.GetHashCode() * 31) + this.Namespace.GetHashCode()) * 31) + (this.Source?.GetHashCode() ?? 0);
		}
	}
}

/// <summary>
/// <c>[JsonConfigDerivedType]</c> が付いた型の情報。識別子の重複検出などに使う。
/// </summary>
internal sealed class DerivedTypeInfo : IEquatable<DerivedTypeInfo> {
	/// <summary>派生型の完全修飾名。</summary>
	public string DerivedTypeName {
		get;
	}

	/// <summary>型識別子。</summary>
	public string Discriminator {
		get;
	}

	/// <summary>登録先の基底型の完全修飾名。基底が見つからない場合は null。</summary>
	public string? BaseTypeName {
		get;
	}

	/// <summary>派生型の宣言位置。</summary>
	public LocationInfo? Location {
		get;
	}

	/// <summary>
	/// <see cref="DerivedTypeInfo"/> を初期化する。
	/// </summary>
	public DerivedTypeInfo(string derivedTypeName, string discriminator, string? baseTypeName, LocationInfo? location) {
		this.DerivedTypeName = derivedTypeName;
		this.Discriminator = discriminator;
		this.BaseTypeName = baseTypeName;
		this.Location = location;
	}

	/// <inheritdoc />
	public bool Equals(DerivedTypeInfo? other) {
		return other is not null
			&& this.DerivedTypeName == other.DerivedTypeName
			&& this.Discriminator == other.Discriminator
			&& this.BaseTypeName == other.BaseTypeName
			&& Equals(this.Location, other.Location);
	}

	/// <inheritdoc />
	public override bool Equals(object? obj) {
		return this.Equals(obj as DerivedTypeInfo);
	}

	/// <inheritdoc />
	public override int GetHashCode() {
		unchecked {
			return (this.DerivedTypeName.GetHashCode() * 31) + this.Discriminator.GetHashCode();
		}
	}
}