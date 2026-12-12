using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Shouldly;
using Xunit;

namespace GenJsonConfig.Tests;

/// <summary>
/// <see cref="ForJsonConverterRegistry"/> の動作を検証するテスト。
/// </summary>
public class ForJsonConverterRegistryTest {
	/// <summary>テスト用の基底モデル。</summary>
	public interface IConcurrentBase {
	}

	/// <summary>テスト用の基底 DTO。</summary>
	public class ConcurrentBaseForJson {
	}

	/// <summary>テスト用の派生モデル（型引数ごとに別の型になる）。</summary>
	public class ConcurrentDerived<T> : IConcurrentBase {
	}

	/// <summary>テスト用の派生 DTO（型引数ごとに別の型になる）。</summary>
	public class ConcurrentDerivedForJson<T> : ConcurrentBaseForJson {
	}

	/// <summary>
	/// 派生型の登録と、ポリモーフィズム設定の適用が別スレッドで同時に行われても例外にならないことを検証する（#15）。
	/// </summary>
	[Fact]
	public void RegisterAndApplyPolymorphism_Concurrently_DoesNotThrow() {
		var registrations = new Action[] {
			() => Register<int>(), () => Register<long>(), () => Register<short>(), () => Register<byte>(),
			() => Register<uint>(), () => Register<ulong>(), () => Register<ushort>(), () => Register<sbyte>(),
			() => Register<float>(), () => Register<double>(), () => Register<decimal>(), () => Register<char>(),
			() => Register<bool>(), () => Register<string>(), () => Register<object>(), () => Register<Guid>(),
		};

		var resolver = new DefaultJsonTypeInfoResolver();
		var options = new JsonSerializerOptions();

		var applyTasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() => {
			for (var i = 0; i < 200; i++) {
				var typeInfo = resolver.GetTypeInfo(typeof(ConcurrentBaseForJson), options);
				ForJsonConverterRegistry.ApplyPolymorphism(typeInfo);
			}
		}));
		var registerTasks = registrations.Select(r => Task.Run(r));

		Should.NotThrow(() => Task.WaitAll([.. applyTasks, .. registerTasks]));
	}

	/// <summary>
	/// 型引数 <typeparamref name="T"/> の派生型を登録する。
	/// </summary>
	private static void Register<T>() {
		ForJsonConverterRegistry.Register<IConcurrentBase, ConcurrentBaseForJson, ConcurrentDerived<T>, ConcurrentDerivedForJson<T>>(
			typeof(T).Name,
			(_, _) => new ConcurrentDerivedForJson<T>());
	}
}