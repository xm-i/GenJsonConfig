using GenJsonConfig.Generators;
using Microsoft.CodeAnalysis;

namespace GenJsonConfig.Demo.Generators;

/// <summary>
/// <see cref="DefaultJsonDtoGenerator"/> を継承し、DTO 生成のトリガーとなる属性を差し替えるサンプル。
/// 独自の属性（<c>GenJsonConfig.Demo.OriginalDtoAttribute</c>）を付けた型に対して DTO を生成する。
/// </summary>
[Generator]
public class JsonDtoGenerator : DefaultJsonDtoGenerator {
	/// <summary>DTO 生成のトリガーとなる独自属性の完全修飾名。</summary>
	protected override string TargetAttribute {
		get;
	} = "GenJsonConfig.Demo.OriginalDtoAttribute";
}