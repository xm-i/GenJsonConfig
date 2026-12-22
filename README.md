# GenJsonConfig

ドメインモデルの JSON シリアライズ用 DTO を自動生成する Source Generator です。
`ReactiveProperty<T>` や `ObservableList<T>` をはじめ、`[assembly: RegisterJsonConfigWrapper]` 属性により**任意のラッパー型**をプラグインとして登録できます。

---

## 解決する課題

通常のシリアライザ（System.Text.Json 等）でドメインモデルを保存・復元しようとすると、以下のような課題に直面します：

- **ラッパー型のシリアライズ**: `ReactiveProperty<T>` などのラッパー型はそのままでは内部値ではなくオブジェクトの内部構造がシリアライズされてしまいます。
- **循環参照のハンドリング**: 親子関係や相互参照を持つモデルをシリアライズすると、無限再帰が発生して実行時にクラッシュします。
- **DI（依存性注入）との連携**: コンストラクタインジェクションを利用しているモデルをデシリアライズで復元する際、標準のシリアライザだけではインスタンス化が困難です。

`GenJsonConfig` は、Source Generator が最適な DTO を自動生成することで、これらの問題を解決します。

---

## 主な機能

- **Source Generator による生成**: 実行時のリフレクションを最小化。Native AOT (`JsonSourceGenerationContext`) にも対応した高速な動作。
- **型マッピング**: `ObservableList<T>` → `T[]?` のようなコレクションは自動的に配列へマッピング。`ReactiveProperty<T>` → `T?` のようなラッパー型は、`[assembly: RegisterJsonConfigWrapper]` でアダプターを登録するとマッピングされます（任意のラッパー型を登録可能）。
- **循環参照のサポート**: 内部的な `___Id` と `___Ref` トークンを用いて、オブジェクトの参照関係を保持したまま保存・復元が可能。
- **DI コンテナ連携**: 生成される `CreateModel` メソッドが `IServiceProvider` を受け取り、DI 経由でモデルを生成・注入。
- **ポリモーフィズム対応**: インターフェースや基底クラスをプロパティに持つ場合も、属性指定により派生型の識別と保存が可能。

---

## クイックスタート

### 1. インストール
`.csproj` にジェネレータを Analyzer として追加します。

```xml
<ItemGroup>
  <ProjectReference Include="..\GenJsonConfig.Generators\GenJsonConfig.Generators.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
</ItemGroup>
```

### 2. ラッパー型の登録（ReactiveProperty を使う場合）
`ReactiveProperty<T>` は組み込みではないため、アダプターを実装してアセンブリ属性で登録します（詳細は「[カスタムラッパー型の登録](#カスタムラッパー型の登録)」）。登録しない場合、getter のみの `ReactiveProperty<T>` プロパティは DTO の対象外になります。

```csharp
using GenJsonConfig;
using GenJsonConfig.Attributes;
using R3;

[assembly: RegisterJsonConfigWrapper(typeof(ReactiveProperty<>), typeof(ReactivePropertyAdapter<>))]

public sealed class ReactivePropertyAdapter<T> : IJsonConfigWrapper<ReactiveProperty<T>, T> {
    public T Get(ReactiveProperty<T> wrapper) => wrapper.Value;
    public void Set(ReactiveProperty<T> wrapper, T value) => wrapper.Value = value;
}
```

### 3. モデルの定義
保存したいモデルに `[GenerateJsonConfigDto]` 属性を付与します。

```csharp
using R3;
using ObservableCollections;
using GenJsonConfig.Attributes;

[GenerateJsonConfigDto]
public class MySettings {
    // ReactiveProperty は（アダプター登録により）内部の型にマッピングされます
    public ReactiveProperty<string> UserName { get; } = new("Antigravity");

    // ObservableList は配列にマッピングされます
    public ObservableList<int> Scores { get; } = new();

    // 通常のプロパティ（public setter が必要）
    public bool IsEnabled { get; set; }
}
```

### 4. コンテキストの定義 (Native AOT 対応)
`JsonSerializerContext` を定義して、生成された DTO をシリアライズ対象に含めます。

```csharp
using System.Text.Json.Serialization;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(MySettingsForJson))]
public partial class MyJsonContext : JsonSerializerContext { }
```

### 5. 保存と読み込み
自動生成された `MySettingsForJson` と、定義した `MyJsonContext` を使用して変換を行います。
`CreateModel` はモデルを DI コンテナから取得するため、モデルを `IServiceCollection` に登録しておく必要があります。

```csharp
// 1. モデルから DTO へ変換して保存
var model = new MySettings();
var dto = MySettingsForJson.CreateJson(model);
// ※ポリモーフィズムを使用する場合は JsonSerializerOptions の設定が必要（後述）
string json = JsonSerializer.Serialize(dto, MyJsonContext.Default.MySettingsForJson);
File.WriteAllText("settings.json", json);

// 2. JSON から DTO を経由してモデルを復元（モデルは DI に登録しておく）
// services.AddTransient<MySettings>();
string loadedJson = File.ReadAllText("settings.json");
var loadedDto = JsonSerializer.Deserialize(loadedJson, MyJsonContext.Default.MySettingsForJson);

// CreateModel は IServiceProvider を通じてモデルを生成します
MySettings restoredModel = MySettingsForJson.CreateModel(loadedDto, serviceProvider)!;
```

---

## 詳細な仕組みと型変換ルール

ジェネレータは `[GenerateJsonConfigDto]` が付与されたモデルクラスを解析し、以下の基準に基づいた DTO（末尾 `ForJson`）を生成します。

### 1. プロパティの収集ルール
モデル内の **public プロパティ** を走査し、以下の条件に合致するものを DTO の対象として収集します。

| プロパティの種類 | 収集条件 | 特記事項 |
| :--- | :--- | :--- |
| **ラッパー型**（`ReactiveProperty<T>` など、`[RegisterJsonConfigWrapper]` で登録したもの） | 常に収集 | getter のみでも対応可能。アダプター経由でアクセスコードを生成 |
| **コレクション型**（`ObservableList<T>`、`List<T>` など） | 常に収集 | getter のみでも対応可能。public な `Add(T)` と `Clear()` を持つ型が対象 |
| **通常のプロパティ** | **public setter** が必須 | デシリアライズ時に値を代入するため |

- **対象外となるプロパティ**:
    - `private`, `internal`, `protected` などの public ではないプロパティ。
    - `{ get; }` のみ、`{ get; private set; }`、`{ get; init; }` の通常のプロパティ（`init` は DI で生成した後に代入できないため）。
    - getter が公開されていないプロパティ（`{ private get; set; }` や `{ set; }`）。保存時に値を読み取れないためです。
    - `static` プロパティとインデクサー。
    - **`[ExcludeProperty]`** 属性が付与されているプロパティ。
    - 基底クラスで宣言されたプロパティ（既定）。含めたい場合は後述の `IncludeBaseProperties` を指定します。
- `Dictionary<TKey, TValue>` のように `Add` が明示的なインターフェース実装になっている型は、コレクションではなく通常のプロパティとして扱います（public setter が必要です）。
- `ImmutableList<T>` や `ImmutableArray<T>` などの不変コレクションも `T[]?` にマッピングされます。復元時に新しいコレクションを代入するため、public setter が必要です（getter のみの場合は対象外）。初期化していない `ImmutableArray<T>` は null として保存されます。
- `ReactiveProperty<T>?` のように null になりうるラッパー型も、次に説明するコレクションと同じように扱います。
- `List<T>?` のように null になりうるコレクションは、復元時に null なら新しいインスタンスを代入してから要素を追加します（public setter と引数なしコンストラクタが必要）。代入できない場合は警告 `GJC004` を出し、null のときは復元をスキップします。保存時は null をそのまま出力します。

#### 基底クラスのプロパティを含める
既定では、そのクラス自身で宣言したプロパティだけが対象です。基底クラス（抽象基底クラスや、属性のない普通の基底クラス）のプロパティも保存したい場合は、`IncludeBaseProperties = true` を指定します。

```csharp
public abstract class EntityBase {
    public string? Id { get; set; }
}

[GenerateJsonConfigDto(IncludeBaseProperties = true)]
public class MySettings : EntityBase {
    public bool IsEnabled { get; set; } // Id と IsEnabled の両方が保存される
}
```

#### JSON の null の扱い
JSON の値が `null`（または項目自体がない）のプロパティは「未指定」として扱い、モデルの値を変更しません。DI で生成されたときの既定値が残ります。
そのため、モデル側で `null` にした値を保存すると `null` が出力されますが、復元すると既定値に戻ります。

---

### 2. 型マッピングと再帰変換
収集されたプロパティは、その内部型に応じて以下のルールで DTO 側の型にマッピングされます。すべて JSON での欠損（null）を許容するため、DTO 側の型は一律で **nullable** になります。

| モデル側の型 | DTO 側の型 | 分類 |
| :--- | :--- | :--- |
| `ReactiveProperty<T>` | `T?` | **ラッパー型**: `.Value` で getter/setter を生成 |
| `ReactiveProperty<TModel>` | `TModelForJson?` | **再帰型**: DTO 変換が連鎖 |
| `ObservableList<T>` | `T[]?` | **コレクション型**: 要素が通常型ならそのまま配列化 |
| `ObservableList<TModel>` | `TModelForJson[]?` | **コレクション×再帰型**: 各要素を DTO 変換して配列化 |
| `MyWrapper<T>`（カスタム登録） | `T?` | **カスタムラッパー型**: アダプター経由で getter/setter を生成 |
| `T`（通常プロパティ） | `T?` | **そのままのマッピング** |

#### 再帰変換の流れ
プロパティの型 `T` 自体に `[GenerateJsonConfigDto]` が付与されている場合、ジェネレータはその型を DTO 型（`TForJson`）へ置き替えます。
これにより、モデルのツリー構造全体が連鎖的に DTO 化され、`CreateJson` / `CreateModel` 内部でも再帰的に変換メソッドが呼び出されます。

> [!NOTE]
> `Color` のように `[GenerateJsonConfigDto]` を持たない外部ライブラリの型は、DTO 上でもそのままの型として出力されます。これらをシリアライズするには別途 `JsonConverter` の登録が必要です。

---

### 3. 生成される DTO の構造
ジェネレータによって出力されるクラスは以下の仕様を持ちます。

- **命名規則**: `[モデル名]ForJson` という名前で生成されます。生成ファイル名は `[モデル名]ForJson.g.cs` です（別の名前空間に同名のモデルがある場合のみ、`[名前空間].[モデル名]ForJson.g.cs`。大文字小文字だけが違うモデルには、さらに連番が付きます）。
- **名前空間**: 元のモデルと **全く同じ名前空間** に生成されます。
- **物理構造**: **`public partial class`** として生成されます。モデルまたは継承元のモデルが `internal` の場合は `internal partial class` になります。
    - `partial` であるため、ユーザー側で独自のメソッドやプロパティを追加して拡張することが可能です。
- **オブジェクト識別子**: 循環参照を解決するためのメタ情報として、すべての DTO クラスに自動的に `string? ___Id` と `string? ___Ref` プロパティが追加されます。

---

## 高度な機能

### 循環参照の解決
親子で互いに参照し合っている場合でも、標準でシリアライズ可能です。内部的に `___Id` と `___Ref` トークンが発行され、デシリアライズ時に同一のインスタンスとして復元されます。

`___Ref` が、参照先の `___Id` より先に処理されるプロパティにある場合（モデルのプロパティの宣言順を入れ替えた場合など）も、参照先を先に復元して解決します。
存在しない ID を参照している場合や、参照先の型が合わない場合は `InvalidOperationException` になります。

### ポリモーフィズム（多態性）
インターフェースや基底クラス（抽象クラス）をプロパティに持つ場合も、属性による識別により型情報を保持したまま保存できます。

#### 1. 属性の付与
基底型と派生型のそれぞれに適切な属性を付与します。

```csharp
// 基底型: [GenerateJsonConfigDto] を付与
[GenerateJsonConfigDto]
public interface IEffect { }

// 派生型: [GenerateJsonConfigDto] と [JsonConfigDerivedType] を付与
[GenerateJsonConfigDto]
[JsonConfigDerivedType("Blur")]
public class BlurEffect : IEffect {
    public ReactiveProperty<float> Radius { get; } = new(0f);
}
```

> [!NOTE]
> `[JsonConfigDerivedType]` に指定した文字列（型識別子）は、JSON 内の `___Type` プロパティとして出力されます。
> 各派生型はアプリケーション起動時に `ModuleInitializer` を通じて自動的にレジストリへ登録されます。

#### 2. シリアライズ設定
ポリモーフィズムを有効にするには、`JsonSerializerOptions` に対して以下の設定（モディファイアの追加）が必要です。

```csharp
var options = new JsonSerializerOptions() {
    // 実行時レジストリに登録された派生型情報を追加する設定
    TypeInfoResolver = MyJsonContext.Default.WithAddedModifier(ForJsonConverterRegistry.ApplyPolymorphism)
};
```

これを行わない場合、`___Type` 識別子が JSON に出力されず、デシリアライズ時に実際の型を解決できなくなります。

### DI コンテナのスコープ制御
生成される `CreateModel` メソッド内で子モデル（ネストされた `ForJson` 型）を処理する際、デフォルトでは引数として渡された `IServiceProvider` がそのまま引き継がれます。
これに対し、**`[JsonConfigCreateScope]`** 属性をプロパティに付与することで、そのプロパティのモデル生成時に毎回新しい DI スコープ (`IServiceScope`) を作成し、それを渡すように制御することが可能です。

```csharp
[GenerateJsonConfigDto]
public class ParentModel {
    // このプロパティの生成時のみ新しく DI スコープを生成する
    [JsonConfigCreateScope]
    public ChildModel ChildA { get; set; }

    // こちらは sp がそのまま引き継がれる (デフォルト)
    public ChildModel ChildB { get; set; }
}
```

パフォーマンス上のオーバーヘッドを避けるため、デフォルトではスコープは作成されません。スコープ付きサービス (`Scoped`) を個別に生成・注入する必要があるプロパティに対してのみこの属性を適用してください。

作成したスコープは自動では Dispose されません（Dispose すると、モデルが保持するスコープ付きサービスも破棄されてしまうため）。
スコープは `ReferenceResolver.CreatedScopes` に記録されるので、モデルを使い終えたタイミングで `DisposeCreatedScopes()` を呼び出して破棄できます。

```csharp
var resolver = new ReferenceResolver();
var model = ParentModelForJson.CreateModel(dto, serviceProvider, resolver);
// ... モデルを使い終えたら
resolver.DisposeCreatedScopes();
```

### カスタムラッパー型の登録

`ReactiveProperty<T>` 以外の任意のラッパー型（例: `Rx.NET の BehaviorSubject<T>` や自作のラッパークラス）も、
`[assembly: RegisterJsonConfigWrapper]` 属性で登録することでジェネレータに認識させることができます。

#### 1. アダプターの実装
`IJsonConfigWrapper<TWrapper, TInner>` を実装したオープンジェネリックのアダプタークラスを作成します。

```csharp
using GenJsonConfig;

// 自作のラッパー型: MyBox<T> は .Content プロパティで内部値を保持するとする
public class MyBoxAdapter<T> : IJsonConfigWrapper<MyBox<T>, T> {
    public T Get(MyBox<T> wrapper) => wrapper.Content;
    public void Set(MyBox<T> wrapper, T value) => wrapper.Content = value;
}
```

#### 2. アセンブリ属性で登録
プロジェクト内の任意の `.cs` ファイルに `assembly:` 属性を記述します。

```csharp
using GenJsonConfig.Attributes;
using MyApp; // MyBox<T> のある名前空間

[assembly: RegisterJsonConfigWrapper(typeof(MyBox<>), typeof(MyBoxAdapter<>))]
```

これだけで、以後 `MyBox<T>` を使用するすべてのモデルプロパティが自動的に `T?` にマッピングされ、
`MyBoxAdapter<T>` 経由でアクセスコードが生成されます。

> [!NOTE]
> `[assembly: RegisterJsonConfigWrapper]` は参照アセンブリ側に記述しても認識されます。
> ライブラリとしてアダプターと登録をパッケージングし、利用側プロジェクトで参照するだけで有効になります。

### カスタム JsonConverter の利用
`Color` 型のように、ジェネレータ側で DTO 化をサポートしていない型を扱う場合は、System.Text.Json 標準の `JsonConverter` を利用します。

```csharp
// JsonSourceGenerationContext 等に Converter を登録
[JsonSourceGenerationOptions(Converters = [typeof(ColorJsonConverter)])]
[JsonSerializable(typeof(MySettingsForJson))]
public partial class MyJsonContext : JsonSerializerContext { }
```

#### 利用方法
定義した `MyJsonContext` を使用して、リフレクションを最小化したシリアライズ・デシリアライズを行います。ポリモーフィズムを併用する場合は、オプションを介してコンテキストを生成します。

```csharp
// 1. ポリモーフィズム設定を含んだオプションを作成
var options = new JsonSerializerOptions(MyJsonContext.Default.Options) {
    TypeInfoResolver = MyJsonContext.Default.WithAddedModifier(ForJsonConverterRegistry.ApplyPolymorphism)
};

// 2. シリアライズの実行 (options を渡すことでモディファイアが適用される)
string json = JsonSerializer.Serialize(dto, options);

// 3. デシリアライズの実行
var loadedDto = JsonSerializer.Deserialize<MySettingsForJson>(json, options);
```

---

## 生成されるコードの仕様

`[GenerateJsonConfigDto]` を付与したクラスに対し、`obj/` ディレクトリ配下に `[モデル名]ForJson.g.cs` という名前でソースコードが自動生成されます。

### 変換のイメージ（Before / After）

以下のようなドメインモデルを定義した場合の、生成コードの構造です。

#### 元のモデル定義
```csharp
[GenerateJsonConfigDto]
public class MySettings {
    public ReactiveProperty<string> UserName { get; } = new("");
    public string Theme { get; set; } = "Dark";
}
```

#### 自動生成されるコードのイメージ
```csharp
// MySettingsForJson.g.cs (抜粋)
public partial class MySettingsForJson {
    public string? ___Id { get; set; }
    public string? ___Ref { get; set; }

    public string? UserName { get; set; }
    public string? Theme { get; set; }

    // DTO からモデルへの変換
    public static MySettings? CreateModel(MySettingsForJson? json, IServiceProvider sp, ReferenceResolver? resolver = null) {
        if (json is null) return null;
        if (json.___Ref is { } @ref) return resolver?.Resolve<MySettings>(@ref);

        resolver ??= new ReferenceResolver();
        var model = sp.GetRequiredService<MySettings>();
        if (json.___Id is { } id) resolver.Add(id, model);

        // 各プロパティの値を反映
        if (json.UserName is { } v1) model.UserName.Value = v1;
        if (json.Theme is { } v2) model.Theme = v2;

        return model;
    }

    // モデルから DTO への変換
    public static MySettingsForJson? CreateJson(MySettings? model, ReferenceTracker? tracker = null) {
        if (model is null) return null;

        tracker ??= new ReferenceTracker();
        if (tracker.GetOrAddId(model) is { } refId) {
            return new MySettingsForJson { ___Ref = refId };
        }

        return new MySettingsForJson {
            ___Id = tracker.GetId(model),
            UserName = model.UserName.Value,
            Theme = model.Theme
        };
    }
}
```

---

## 注意事項と制限事項

- **サポート対象**: `class` および `interface` のみが対象です。`record` や `struct` には非対応です。
- **ネスト型・ジェネリック型**: 他の型の中で宣言したクラスや、ジェネリッククラスには対応していません。属性を付けるとエラー `GJC001` になります。
- **複数の基底型**: DTO は単一継承のため、`[GenerateJsonConfigDto]` 付きのインターフェースを複数実装した派生型は、最初の 1 つにしか登録されません（警告 `GJC005`）。
- **具象クラスの継承**: 識別子による型の区別が働くのは、基底型がインターフェースか抽象クラスの場合だけです。`[GenerateJsonConfigDto]` 付きの具象クラスを継承した型は単独で保存・復元できますが、基底の具象クラス型のプロパティに入れると、基底側の値だけが保存されます。基底側の値も含めて保存するには、派生側に `IncludeBaseProperties = true` を指定します。
- **デシリアライズの要件**: 通常のプロパティは `public setter` を持っている必要があります。
- **DI 前提**: `CreateModel` は `IServiceProvider` を利用してインスタンスを生成する設計になっています。
- **対応コンパイラ**: ジェネレータは Roslyn 4.8（.NET 8 SDK / Visual Studio 2022 17.8）以降で動作します。

### 診断一覧

| ID | 重要度 | 内容 |
| :--- | :--- | :--- |
| `RJG001` | 警告 | 生成中に予期しない例外が発生した |
| `GJC001` | エラー | ネスト型・ジェネリック型など、DTO 生成に対応していない型に属性が付いている |
| `GJC002` | エラー | 同じ基底型の中で型識別子（`[JsonConfigDerivedType]`）が重複している |
| `GJC003` | 警告 | `[JsonConfigDerivedType]` が付いているが、DTO 生成対象のインターフェースまたは抽象クラスの基底が見つからない |
| `GJC004` | 警告 | null になりうるコレクションやラッパー型に、新しいインスタンスを代入できない |
| `GJC005` | 警告 | DTO 生成対象の基底型を複数持つ（最初の 1 つにしか登録されない） |

---

## ライセンス
本プロジェクトは MIT ライセンスの下で公開されています。
