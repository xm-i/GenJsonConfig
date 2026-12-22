using System.Collections.Immutable;
using GenJsonConfig.Attributes;
using ObservableCollections;
using R3;

namespace GenJsonConfig.Tests.Robustness;

/// <summary>値の保存と復元の検証に使う列挙型。</summary>
public enum Level {
	/// <summary>既定値。</summary>
	None = 0,
	/// <summary>負の値。</summary>
	Negative = -1,
	/// <summary>最大値。</summary>
	Max = int.MaxValue,
}

/// <summary>様々な型の値を持つモデル。</summary>
[GenerateJsonConfigDto]
public class ValueModel {
	/// <summary>文字列。</summary>
	public string Text { get; set; } = "default";

	/// <summary>整数。</summary>
	public long Integer { get; set; } = 1;

	/// <summary>浮動小数点数。</summary>
	public double Floating { get; set; } = 1.5;

	/// <summary>10 進数。</summary>
	public decimal Decimal { get; set; } = 1.5m;

	/// <summary>真偽値。既定値が true のため、false が失われないことの検証に使う。</summary>
	public bool Flag { get; set; } = true;

	/// <summary>列挙型。</summary>
	public Level Level { get; set; } = Level.Max;

	/// <summary>GUID。</summary>
	public Guid Id { get; set; } = Guid.Empty;

	/// <summary>日時。</summary>
	public DateTimeOffset Date { get; set; } = DateTimeOffset.UnixEpoch;

	/// <summary>時間間隔。</summary>
	public TimeSpan Span { get; set; } = TimeSpan.FromSeconds(1);

	/// <summary>null 許容の整数。</summary>
	public int? Optional { get; set; } = 5;

	/// <summary>バイト列。</summary>
	public byte[] Bytes { get; set; } = [];
}

/// <summary>既定値を持つコレクションのモデル。</summary>
[GenerateJsonConfigDto]
public class CollectionModel {
	/// <summary>初期要素を持つリスト。</summary>
	public List<int> Numbers { get; } = [1, 2, 3];

	/// <summary>重複を許さない集合。</summary>
	public HashSet<string> Names { get; } = ["initial"];

	/// <summary>辞書。</summary>
	public Dictionary<string, int> Map { get; set; } = new() { ["initial"] = 1 };

	/// <summary>null の要素を許すリスト。</summary>
	public ObservableList<string?> Nullable { get; } = [];

	/// <summary>入れ子のリスト。</summary>
	public List<List<int>> Nested { get; } = [];
}

/// <summary>あらゆる種類のプロパティから自分自身を参照できるノード。</summary>
[GenerateJsonConfigDto]
public class Node {
	/// <summary>名前。</summary>
	public string Name { get; set; } = "";

	/// <summary>通常のプロパティによる参照。</summary>
	public Node? Next {
		get; set;
	}

	/// <summary>ラッパー型による参照。</summary>
	public ReactiveProperty<Node?> Current { get; } = new();

	/// <summary>コレクションによる参照。</summary>
	public ObservableList<Node?> Children { get; } = [];

	/// <summary>ポリモーフィックな参照。</summary>
	public IShape? Shape {
		get; set;
	}
}

/// <summary>ポリモーフィックな基底インターフェース。</summary>
[GenerateJsonConfigDto]
public interface IShape {
}

/// <summary>ほかのオブジェクトを参照する派生型。識別子に特殊文字を含む。</summary>
[GenerateJsonConfigDto]
[JsonConfigDerivedType("group\"\\\n図形")]
public class GroupShape : IShape {
	/// <summary>所有者（循環参照）。</summary>
	public Node? Owner {
		get; set;
	}

	/// <summary>含まれる図形。</summary>
	public List<IShape> Items { get; } = [];
}

/// <summary>値だけを持つ派生型。</summary>
[GenerateJsonConfigDto]
[JsonConfigDerivedType("circle")]
public class CircleShape : IShape {
	/// <summary>半径。</summary>
	public double Radius {
		get; set;
	}
}

/// <summary>識別子を付け忘れた派生型。</summary>
[GenerateJsonConfigDto]
public class ForgottenShape : IShape {
	/// <summary>値。</summary>
	public int Value {
		get; set;
	}
}

/// <summary>多段継承の抽象基底。</summary>
[GenerateJsonConfigDto]
public abstract class Animal {
}

/// <summary>多段継承の中間の型。</summary>
[GenerateJsonConfigDto(IncludeBaseProperties = true)]
[JsonConfigDerivedType("dog")]
public class Dog : Animal {
	/// <summary>名前。</summary>
	public string Name { get; set; } = "";
}

/// <summary>多段継承の末端の型。</summary>
[GenerateJsonConfigDto(IncludeBaseProperties = true)]
[JsonConfigDerivedType("puppy")]
public class Puppy : Dog {
	/// <summary>月齢。</summary>
	public int Months {
		get; set;
	}
}

/// <summary>多段継承の型を、それぞれの型で持つモデル。</summary>
[GenerateJsonConfigDto]
public class Zoo {
	/// <summary>抽象基底の型で持つ動物。</summary>
	public List<Animal> Animals { get; } = [];

	/// <summary>末端の型で持つ動物。</summary>
	public Puppy? Favorite {
		get; set;
	}
}

/// <summary>具象クラスの基底。</summary>
[GenerateJsonConfigDto]
public class BaseSettings {
	/// <summary>共通の値。</summary>
	public string Common { get; set; } = "";

	/// <summary>自分自身への参照。</summary>
	public ExtendedSettings? Link {
		get; set;
	}
}

/// <summary>具象クラスを継承した設定。</summary>
[GenerateJsonConfigDto(IncludeBaseProperties = true)]
public class ExtendedSettings : BaseSettings {
	/// <summary>追加の値。</summary>
	public int Extra {
		get; set;
	}
}

/// <summary>基底と型の違うプロパティを宣言する派生型の基底。</summary>
[GenerateJsonConfigDto]
public class HiddenBase {
	/// <summary>整数の値。</summary>
	public int Value {
		get; set;
	}
}

/// <summary>基底と型の違うプロパティを宣言する派生型。</summary>
[GenerateJsonConfigDto]
public class HidingDerived : HiddenBase {
	/// <summary>文字列の値。</summary>
	public new string Value { get; set; } = "";
}

/// <summary>internal なモデル。</summary>
[GenerateJsonConfigDto]
internal class InternalSettings {
	/// <summary>値。</summary>
	public int Value {
		get; set;
	}
}

/// <summary>不変コレクションを持つモデル。</summary>
[GenerateJsonConfigDto]
public class ImmutableModel {
	/// <summary>初期要素を持つリスト。</summary>
	public ImmutableList<int> List { get; set; } = [9];

	/// <summary>初期化していない配列。</summary>
	public ImmutableArray<Node> Array {
		get; set;
	}

	/// <summary>大文字小文字を区別しない集合。</summary>
	public ImmutableHashSet<string> Set { get; set; } = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase);

	/// <summary>null 許容の集合。</summary>
	public ImmutableSortedSet<int>? Sorted {
		get; set;
	}

	/// <summary>インターフェース型のリスト。</summary>
	public IImmutableList<Node?> Interface { get; set; } = ImmutableList<Node?>.Empty;
}

/// <summary>null 許容のラッパー型を持つモデル。</summary>
[GenerateJsonConfigDto]
public class NullableWrapperModel {
	/// <summary>初期値が null の値。</summary>
	public ReactiveProperty<int>? Value {
		get; set;
	}

	/// <summary>初期値が null の子モデル。</summary>
	public ReactiveProperty<Node?>? Child {
		get; set;
	}

	/// <summary>初期値がある値。</summary>
	public ReactiveProperty<string>? Text { get; set; } = new("default");
}