using System;
using System.Text.Json.Nodes;

namespace AquilaLocal;

/// <summary>
/// Qwen4 35B-A3B ("Unbound", Q4_K_M in two files, Dec 2026). A mixture-of-experts model: about 3B of its 35B
/// weights work on each word, so it writes fast even with part of it in system memory. It is bigger than the
/// laptop's card, so two kinds of weights wait in system memory: its large per-layer word table (always) and the
/// experts of the first few layers (more of them the longer the context). The engine's own fitting is switched off
/// by the word-table rule, so the plan here decides how many layers' experts stay off the card.
///
/// Measured on the laptop (RTX 5090 Laptop 24 GB, engine b13085, q8_0 context cache, its 614 MB picture reader
/// loaded, 8 threads, the same flags Aquila uses):
///   131,072 context: 4 layers' experts off the card = 23.1 GB, ~95 words/s; 6 layers = 22.1 GB, 84 words/s.
///   262,144 context: 10 layers = 22.7 GB, 72 words/s, and it still recalled facts hidden 219k tokens back.
/// So each layer moved off the card frees about 0.5 GB, and 131k more context costs about 2.6 GB.
/// </summary>
public static class Qwen4Moe
{
	private const double GiB = 1073741824.0;

	/// <summary>Size of the measured model (both parts), so another quant of the same model scales the numbers.</summary>
	private const double MeasuredFileBytes = 37308183424.0;

	/// <summary>Its picture reader was loaded in every measurement.</summary>
	private const double MeasuredProjectorBytes = 614194752.0;

	/// <summary>Card memory at peak with every expert on the card and no context, from the measurements above.</summary>
	private const double CardAtZero = 22.5 * GiB;

	/// <summary>Card memory each layer's experts take, from the measurements above.</summary>
	private const double PerLayer = 0.5 * GiB;

	/// <summary>Card memory per token of context (q8_0 cache), from the measurements above.</summary>
	private const double PerToken = 2.6 * GiB / 131072.0;

	/// <summary>Left free on the card for Windows, the screen and the avatar: Gemma's plan peaks the same way.</summary>
	private const double Margin = 0.8 * GiB;

	/// <summary>Fewest layers' experts kept off the card: the fastest setup that was measured.</summary>
	public const int MinExpertLayers = 4;

	/// <summary>Automatic mode's context: twice Gemma's, still ~85-95 words/s.</summary>
	public const int AutoContext = 131072;

	/// <summary>
	/// The launch for this model: everything on the card except the word table and the experts of
	/// <see cref="ExpertLayersFor"/> layers. <paramref name="context"/> 0 means Automatic (131k, smaller only
	/// when even that doesn't fit).
	/// </summary>
	public static InferenceLaunch Plan(InferenceGpu gpu, ModelInfo model, long projectorBytes, int context)
	{
		int native = Math.Clamp(model.NativeContext, 2048, 262144);
		bool auto = context <= 0;
		int ctx = auto ? Math.Min(AutoContext, native) : context;
		int layers = Math.Max(model.BlockCount, MinExpertLayers);
		int experts = ExpertLayersFor(gpu, model, projectorBytes, ctx + 4096);
		while (auto && experts > layers && ctx > 32768)
		{
			ctx /= 2;
			experts = ExpertLayersFor(gpu, model, projectorBytes, ctx + 4096);
		}
		experts = Math.Min(experts, layers);
		double scale = Scale(model);
		// Layers "auto" exactly as measured: the word-table rule already switches the engine's fitting off (it logs
		// "tensor_buft_overrides already set by user, abort" and loads everything else on the card).
		return new InferenceLaunch(gpu.Device, "auto", "q8_0", experts, UseMmap: false, FullOffload: true)
		{
			AutoContext = auto ? ctx : 0,
			TensorOverride = "per_layer_token_embd=CPU",
			// The word table (about 38% of the files) plus the experts left in system memory.
			HostBytes = (long)(model.FileBytes * 0.38 + experts * PerLayer * scale),
			Summary = $"Running on {gpu.Name}, with the experts of {experts} layers and the model's word table in system memory (it stays fast). Conversations up to {InferenceLaunch.Describe(ctx)}."
		};
	}

	/// <summary>How many layers' experts must leave the card for <paramref name="tokens"/> of context to fit.</summary>
	public static int ExpertLayersFor(InferenceGpu gpu, ModelInfo model, long projectorBytes, int tokens)
	{
		double scale = Scale(model);
		double usable = Math.Min(gpu.FreeBytes > 0 ? gpu.FreeBytes : gpu.DedicatedBytes, gpu.DedicatedBytes);
		double need = CardAtZero * scale + PerToken * tokens + (projectorBytes > 0 ? projectorBytes - MeasuredProjectorBytes : -MeasuredProjectorBytes - 0.25 * GiB);
		double over = need - (usable - Margin);
		int layers = (int)Math.Ceiling(over / (PerLayer * scale));
		return Math.Max(MinExpertLayers, layers);
	}

	private static double Scale(ModelInfo model) => model.FileBytes > 0 ? Math.Clamp(model.FileBytes / MeasuredFileBytes, 0.5, 2.0) : 1.0;

	/// <summary>
	/// Request settings this model needs, applied to every chat request at the one place they all pass through.
	/// Thinking: its template takes "reasoning_effort" beside enable_thinking, and the two must agree (the engine
	/// defaults enable_thinking to true, so "off" alone fails with "Conflicting thinking settings"); when thinking
	/// is on it thinks briefly ("low"), which suits roleplay. Sampling: Qwen's own recommendation (temperature at most
	/// 0.7, top_p 0.95, top_k 20, repeat penalty at most 1.05); lower temperatures that a chore asked for are kept.
	/// It tends to run long, so every prompt carries a short note to keep replies tight, and thinking gets a little
	/// room of its own so it doesn't eat the reply. <paramref name="counting"/>: only what changes the prompt.
	/// </summary>
	public static JsonObject Adapt(JsonObject payload, bool counting)
	{
		JsonObject p = (JsonObject)payload.DeepClone();
		JsonObject kwargs = p["chat_template_kwargs"] as JsonObject ?? new JsonObject();
		bool thinking = false;
		try
		{
			thinking = kwargs["enable_thinking"]?.GetValue<bool>() ?? false;
		}
		catch (InvalidOperationException)
		{
		}
		kwargs["enable_thinking"] = thinking;
		kwargs["reasoning_effort"] = thinking ? "low" : "off";
		p["chat_template_kwargs"] = kwargs;
		if (p["messages"] is JsonArray messages && messages.Count > 0 && messages[0] is JsonObject first && (string?)first["role"] == "system" && first["content"] is JsonValue value && value.TryGetValue(out string? text) && text != null && !text.Contains(TightNote, StringComparison.Ordinal))
		{
			first["content"] = text.TrimEnd() + "\n\n" + TightNote;
		}
		if (counting)
		{
			return p;
		}
		if (Number(p, "max_tokens") is double limit && limit > 0)
		{
			int room = (int)limit;
			if (p["response_format"] != null)
			{
				// A JSON answer cut off by the limit used to be thrown away whole ("Answer for me" came back empty,
				// thoughts and outings silently failed): it writes about twice what Gemma does, so give it twice the room.
				room = Math.Max(room * 2, room + 600);
			}
			if (thinking)
			{
				room += 512;
			}
			p["max_tokens"] = room;
		}
		p["temperature"] = Math.Min(Number(p, "temperature") ?? 0.7, 0.7);
		p["top_p"] = Math.Min(Number(p, "top_p") ?? 0.95, 0.95);
		double topK = Number(p, "top_k") ?? 0;
		p["top_k"] = topK <= 0 || topK > 20 ? 20 : (int)topK;
		p["repeat_penalty"] = Math.Min(Number(p, "repeat_penalty") ?? 1.0, 1.05);
		return p;
	}

	/// <summary>
	/// Its own voice runs literary: quirky asides, clever metaphors, wry self-aware narration, long novel-style
	/// paragraphs ("like reading a hipster's novel", Takeru, Dec 2026). The story ideas it invents are welcome; the
	/// prose style isn't, nor the length (Tanya averaged 512 words a reply on it against 89 on Gemma). Every prompt asks
	/// for plain, spoken writing of a natural length instead, as a default that a companion's own described way of
	/// talking overrides (Takeru wants personalities to win).
	/// </summary>
	public const string TightNote = "How to write (defaults: if the character description above says how this character talks or writes, such as poetic, flowery, formal, chatty or long-winded, follow that instead of these defaults): like a real person talking or texting, not like a novelist. Plain everyday words, mostly what people say and do, short sentences. " +
		"No clever metaphors, quirky asides, wry observations about yourself, or poetic description; no em-dashes. Keep any narration to a brief line of action. " +
		"Keep replies about as long as a person would actually say or text in the moment: most are a short paragraph or two (under about 150 words); go longer only when a scene is truly moving forward. " +
		"Say each thing once, stop when the moment lands, and never pad to fill space. Inventing fresh story details is good; dressing them up in fancy prose is not.";

	private static double? Number(JsonObject p, string key)
	{
		// Read through the JSON text: a value set from an int can't be read back as a double directly.
		return p[key] is JsonValue v && double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : null;
	}

	/// <summary>
	/// A reply that ran into its length limit, cut back to its last full sentence (closing quotes and asterisks
	/// kept), or null when no sentence ends in its second half.
	/// </summary>
	public static string? TrimToSentence(string answer)
	{
		string text = answer.TrimEnd();
		int end = text.LastIndexOfAny(new[] { '.', '!', '?', '…' });
		if (end < 0 || end < text.Length * 0.5)
		{
			return null;
		}
		int stop = end + 1;
		while (stop < text.Length && "\"'”’*)_".IndexOf(text[stop]) >= 0)
		{
			stop++;
		}
		return text.Substring(0, stop);
	}
}
