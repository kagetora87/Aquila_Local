using System.Text.Json.Nodes;

namespace AquilaLocal;

public static class ChatSampling
{
	public static void Apply(JsonObject payload, Settings settings, bool supportsDry)
	{
		InferencePreferences inference = settings.Inference;
		if (inference == null || !inference.Creative)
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
		}
	}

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
			// The whole conversation: the server takes a token count here, not -1.
			payload["dry_penalty_last_n"] = System.Math.Max(4096, contextTokens);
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
	}
}
