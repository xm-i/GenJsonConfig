namespace GenJsonConfig;

/// <summary>
/// CreateModel (DTO -> Model) 時に、<c>___Id</c> / <c>___Ref</c> に基づいてインスタンスを解決するためのリゾルバー。
/// </summary>
public sealed class ReferenceResolver {
	/// <summary>ID から復元済みインスタンスへの対応。</summary>
	private readonly Dictionary<string, object> _idToObject = new Dictionary<string, object>();

	/// <summary>ID から、まだ復元していない DTO とその復元処理への対応（前方参照の解決用）。</summary>
	private readonly Dictionary<string, (object Dto, Func<object, IServiceProvider, ReferenceResolver, object?> Factory)> _idToDto = new();

	/// <summary>復元中に作成した DI スコープ。</summary>
	private readonly List<IDisposable> _createdScopes = new List<IDisposable>();

	/// <summary>最初に復元を始めた DTO（前方参照の探索の起点）。</summary>
	private IReferenceIndexable? _root;

	/// <summary>前方参照の探索のために DTO ツリーを走査済みかどうか。</summary>
	private bool _indexed;

	/// <summary>
	/// <c>[JsonConfigCreateScope]</c> により復元中に作成された DI スコープの一覧。
	/// 既定では Dispose されないため、必要に応じて <see cref="DisposeCreatedScopes"/> で破棄する。
	/// </summary>
	public IReadOnlyList<IDisposable> CreatedScopes {
		get {
			return this._createdScopes;
		}
	}

	/// <summary>
	/// 指定した ID でインスタンスを登録します。
	/// </summary>
	public void Add(string id, object model) {
		this._idToObject[id] = model;
	}

	/// <summary>
	/// 指定した ID に対応するインスタンスを解決します。見つからない場合は null を返します。
	/// </summary>
	/// <exception cref="InvalidOperationException">登録済みのインスタンスが <typeparamref name="T"/> でない場合。</exception>
	public T? Resolve<T>(string id) where T : class {
		if (this._idToObject.TryGetValue(id, out var model)) {
			return Cast<T>(id, model);
		}
		return null;
	}

	/// <summary>
	/// 指定した ID に対応するインスタンスを解決します。
	/// まだ復元されていない場合は、DTO ツリーから参照先を探して先に復元します（前方参照）。
	/// 見つからない場合は null を返します。
	/// </summary>
	/// <param name="id">参照先の ID。</param>
	/// <param name="sp">参照先を先に復元する場合に使う <see cref="IServiceProvider"/>。</param>
	/// <exception cref="InvalidOperationException">参照先のインスタンスが <typeparamref name="T"/> でない場合。</exception>
	public T? Resolve<T>(string id, IServiceProvider sp) where T : class {
		if (this.Resolve<T>(id) is { } resolved) {
			return resolved;
		}

		this.EnsureIndexed();
		if (!this._idToDto.TryGetValue(id, out var entry)) {
			return null;
		}

		// 参照先の DTO を先に復元する。復元処理の中で Add(id, model) により登録される。
		var model = entry.Factory(entry.Dto, sp, this);
		return model is null ? null : Cast<T>(id, model);
	}

	/// <summary>
	/// 生成コードの CreateModel の開始時に呼び出される。
	/// 最初の呼び出しでは DTO を前方参照の探索の起点として記録する。
	/// 指定した ID のインスタンスが（前方参照の解決により）すでに復元済みなら、それを返す。
	/// </summary>
	/// <param name="json">復元しようとしている DTO。</param>
	/// <param name="id">DTO の <c>___Id</c>。</param>
	/// <param name="created">すでに復元済みのインスタンス。</param>
	/// <returns>すでに復元済みなら true。</returns>
	public bool TryGetCreated<T>(object json, string? id, out T? created) where T : class {
		if (this._root is null && json is IReferenceIndexable indexable) {
			this._root = indexable;
		}

		if (id is not null && this.Resolve<T>(id) is { } existing) {
			created = existing;
			return true;
		}

		created = null;
		return false;
	}

	/// <summary>
	/// 前方参照の解決用に、<c>___Id</c> を持つ DTO とその復元処理を登録する。
	/// 生成コードの <see cref="IReferenceIndexable.CollectReferences"/> から呼び出される。同じ ID は最初の登録を優先する。
	/// </summary>
	/// <param name="id">DTO の <c>___Id</c>。</param>
	/// <param name="dto">DTO。</param>
	/// <param name="factory">DTO からモデルを復元する処理。</param>
	/// <returns>新しく登録した場合は true（配下の走査を続ける）。</returns>
	public bool IndexDto(string id, object dto, Func<object, IServiceProvider, ReferenceResolver, object?> factory) {
		if (this._idToDto.ContainsKey(id)) {
			return false;
		}
		this._idToDto.Add(id, (dto, factory));
		return true;
	}

	/// <summary>
	/// 復元中に作成した DI スコープを記録し、そのまま返す。生成コードから呼び出される。
	/// </summary>
	/// <param name="scope">作成したスコープ。</param>
	public TScope TrackScope<TScope>(TScope scope) where TScope : IDisposable {
		this._createdScopes.Add(scope);
		return scope;
	}

	/// <summary>
	/// <see cref="CreatedScopes"/> のスコープをすべて Dispose し、一覧を空にする。
	/// </summary>
	public void DisposeCreatedScopes() {
		foreach (var scope in this._createdScopes) {
			scope.Dispose();
		}
		this._createdScopes.Clear();
	}

	/// <summary>
	/// 前方参照の探索のため、起点の DTO から配下の DTO を一度だけ走査する。
	/// </summary>
	private void EnsureIndexed() {
		if (this._indexed) {
			return;
		}
		this._indexed = true;
		this._root?.CollectReferences(this);
	}

	/// <summary>
	/// 解決したインスタンスを指定した型に変換する。型が合わない場合は分かりやすいメッセージの例外を投げる。
	/// </summary>
	private static T Cast<T>(string id, object model) where T : class {
		if (model is T typed) {
			return typed;
		}
		throw new InvalidOperationException(
			$"Reference '{id}' points to an instance of type '{model.GetType().FullName}', which is not assignable to '{typeof(T).FullName}'.");
	}
}