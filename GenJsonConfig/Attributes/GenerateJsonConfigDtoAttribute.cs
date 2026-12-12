namespace GenJsonConfig.Attributes;

/// <summary>
/// この属性が付与されたクラスまたはインターフェースに対して、JSON シリアライズ用の DTO と変換メソッドを自動生成します。
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = false)]
public class GenerateJsonConfigDtoAttribute : Attribute {
	/// <summary>
	/// 基底クラスで宣言されたプロパティも DTO に含めるかどうか。既定は false（この型で宣言したプロパティのみ）。
	/// true にすると、抽象基底クラスや属性のない基底クラスのプロパティも保存・復元の対象になる。
	/// </summary>
	public bool IncludeBaseProperties {
		get; set;
	}
}