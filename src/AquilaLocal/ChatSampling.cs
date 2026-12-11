using System.Text.Json.Nodes;

namespace AquilaLocal;

public static class ChatSampling
{
	public static void Apply(JsonObject payload, Settings settings, bool supportsDry)
	{
		string mode = EffectiveMode(settings);
		if (mode == "Coding")
		{
			// Precise sampling for agentic coding & strict JSON tool calls: low temperature, no DRY/XTC penalties.
			payload["temperature"] = 0.25;
			payload["top_p"] = 0.9;
			payload["top_k"] = 40;
			payload["min_p"] = 0.05;
			payload["repeat_penalty"] = 1.0;
			payload["samplers"] = SensibleFirst();
			return;
		}
		InferencePreferences? inference = settings.Inference;
		if (mode == "Balanced" || inference == null)
		{
			payload["temperature"] = settings.Temperature;
			payload["top_p"] = (settings.Thinking ? 0.95 : 0.8);
			payload["top_k"] = 20;
			payload["min_p"] = 0;
			payload["repeat_penalty"] = 1;
			return;
		}
		payload["temperature"] = inference.CreativeTemperature;
		payload["top_p"] = inference.TopP;
		payload["top_k"] = 0;
		payload["min_p"] = inference.MinP;
		payload["repeat_penalty"] = ((supportsDry || inference.DryMultiplier == 0.0) ? 1.0 : 1.05);
		if (supportsDry)
		{
			payload["dry_multiplier"] = inference.DryMultiplier;
			payload["dry_base"] = inference.DryBase;
			payload["dry_allowed_length"] = inference.DryAllowedLength;
			payload["dry_penalty_last_n"] = 4096;
			payload["samplers"] = SensibleFirst();
		}
	}

	public static string EffectiveMode(Settings settings)
	{
		if (settings.SamplingMode is "Creative" or "Coding" or "Balanced")
		{
			return settings.SamplingMode;
		}
		return (settings.Inference?.Creative == true) ? "Creative" : "Balanced";
	}

	/// <summary>
	/// The order the engine applies its samplers in, with "only words that make sense here" first.
	/// The engine's own order applies the anti-repetition penalties first and the min_p cut after them, so when a
	/// penalty pushed the natural next word down, min_p was measured against whatever was left on top: a stray
	/// symbol, a word glued on without its space, a word from another language. Over a long chat that turned replies
	/// into slurred text (Mae, Dec 2026). With min_p (and top_k/top_p) first, the penalties only choose among words
	/// that were sensible to begin with, so they can still steer away from a repeat but never into gibberish.
	/// </summary>
	public static JsonArray SensibleFirst() => new JsonArray("top_k", "top_p", "min_p", "penalties", "dry", "xtc", "temperature");

	/// <summary>
	/// How far back her anti-repetition looks, in tokens: about the last dozen exchanges. Looking over the whole
	/// 64k chat (persona, memories and all) blocked almost every common three-word phrase she had ever used, which
	/// is what pushed long chats toward garbled wording. Pet phrases from further back are handled by the worn-words
	/// note in her prompt (Momentum), which names them instead of blocking them.
	/// </summary>
	public const int CompanionRepeatWindow = 6144;

	/// <summary>
	/// A companion's own anti-repetition, on top of the chat settings: DRY over the whole conversation (so a pet phrase
	/// from far back still counts) with a light presence penalty, and with "strong" XTC too (it sometimes skips the most
	/// obvious next word). Without DRY, a gentle repeat penalty.
	/// Measured 2026-11-30 on Vicki's chats (blind picks by you): these "light" values beat the old ones 5 of 5 and
	/// halved repeated phrasing; "strong" cut it to a third and won 4 of 5.
	/// </summary>
	public static void ApplyCompanion(JsonObject payload, string level, bool supportsDry, int contextTokens)
	{
		level = AquilaLocal.Companion.RepetitionLevels.Normalize(level);
		if (level == AquilaLocal.Companion.RepetitionLevels.Off)
		{
			return;
		}
		bool strong = level == AquilaLocal.Companion.RepetitionLevels.Strong;
		if (supportsDry)
		{
			double already = (double?)payload["dry_multiplier"] ?? 0.0;
			payload["dry_multiplier"] = System.Math.Max(already, 1.0);
			payload["dry_base"] = 1.75;
			payload["dry_allowed_length"] = 3;
			// Tags (<action>, </thought>), sentence endings and line breaks are meant to repeat: they break up the
			// matching, so the penalty only falls on repeated wording. Without these it pushed the model into
			// "</saction>", dropped full stops and odd spellings to avoid repeating its own markup.
			payload["dry_sequence_breakers"] = new JsonArray("\n", ":", "\"", "*", "<", ">", "/", ".", ",", "!", "?", "…");
			// The recent conversation (the server takes a token count here, not -1).
			payload["dry_penalty_last_n"] = System.Math.Min(CompanionRepeatWindow, System.Math.Max(1024, contextTokens));
			payload["repeat_penalty"] = 1.0;
		}
		else
		{
			payload["repeat_penalty"] = strong ? 1.1 : 1.05;
			payload["repeat_last_n"] = 1024;
		}
		payload["presence_penalty"] = 0.2;
		if (strong)
		{
			payload["xtc_probability"] = 0.5;
			payload["xtc_threshold"] = 0.1;
		}
		payload["samplers"] = SensibleFirst();
	}

	/// <summary>
	/// Settings for writing a reply again after one came out garbled: no repetition penalties or XTC at all, a
	/// slightly calmer temperature, and the sensible-words-first order. Plain, clear wording matters more here than
	/// variety.
	/// </summary>
	public static void Gentle(JsonObject payload)
	{
		foreach (string key in new[] { "dry_multiplier", "dry_base", "dry_allowed_length", "dry_penalty_last_n", "dry_sequence_breakers", "presence_penalty", "frequency_penalty", "xtc_probability", "xtc_threshold", "repeat_last_n" })
		{
			payload.Remove(key);
		}
		payload["repeat_penalty"] = 1.0;
		double temperature = (double?)payload["temperature"] ?? 0.8;
		payload["temperature"] = System.Math.Min(temperature, 0.8);
		double minP = (double?)payload["min_p"] ?? 0.0;
		payload["min_p"] = System.Math.Max(minP, 0.08);
		payload["samplers"] = SensibleFirst();
	}
}
