namespace GenJsonConfig;

/// <summary>
/// 生成された DTO が実装する、参照解決用のインターフェース。
/// <c>___Ref</c> の参照先がまだ復元されていないときに、DTO ツリー全体から <c>___Id</c> を持つ DTO を探すために使う。
/// </summary>
public interface IReferenceIndexable {
	/// <summary>
	/// 自身と配下の DTO のうち <c>___Id</c> を持つものを <paramref name="resolver"/> に登録する。
	/// </summary>
	/// <param name="resolver">登録先のリゾルバー。</param>
	public void CollectReferences(ReferenceResolver resolver);
}