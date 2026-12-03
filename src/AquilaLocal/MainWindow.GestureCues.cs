using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AquilaLocal.Companion;

namespace AquilaLocal;

/// <summary>
/// She picks her avatar's animation herself (a &lt;gesture&gt; cue from the list in her prompt), and an animation can
/// bring its own soundboard sounds: one of them, at random, plays with it, and isn't played again if she also cued it.
/// </summary>
public partial class MainWindow
{
	/// <summary>Plays sounds that come with an animation (separate from cued sounds, so neither cuts the other off).</summary>
	private readonly SoundboardPlayer gestureSounds = new SoundboardPlayer();

	/// <summary>Sound files that played with an animation during the reply being written, so a cue for the same one is skipped.</summary>
	private readonly HashSet<string> gestureSoundFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	/// <summary>The animations her avatar has, for her prompt ("" with none, or when they can't be read).</summary>
	private string GesturePromptFor(string personaId)
	{
		try
		{
			PersonaConfig config = companion.Registry.LoadConfig(personaId);
			string root = companion.AvatarFolder(config.Avatar) ?? sharedSpriteRoot;
			if (root.Length == 0 || !Directory.Exists(root))
			{
				return "";
			}
			IEnumerable<GestureOption> options = SpriteLibrary.Load(root)
				.Where((SpriteAnimation a) => a.Kind == SpriteKind.Gesture)
				.Select((SpriteAnimation a) => new GestureOption(a.Name, a.Meta.Description ?? "", a.Meta.Sounds ?? new List<string>()));
			return GestureCues.Prompt(options);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
		{
			return "";
		}
	}

	/// <summary>
	/// In her chats the side engine reads each thing she does and picks the animation that shows it (by the activity,
	/// not her mood). Null when the model isn't loaded; the word matcher then guesses as before.
	/// </summary>
	private Func<IReadOnlyList<GestureOption>, string, Task<string?>>? GesturePicker(string name, string scene)
	{
		if (!engine.Ready || name.Trim().Length == 0)
		{
			return null;
		}
		return async delegate(IReadOnlyList<GestureOption> options, string action)
		{
			using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
			string answer = await AskInnerLifeAsync(StoryOf.None, GestureCues.PickSystem(name), GestureCues.PickUser(options, scene, action), timeout.Token, maxTokens: 40, temperature: 0.1).ConfigureAwait(false);
			return GestureCues.ParsePick(answer, options.Select((GestureOption o) => o.Name));
		};
	}

	/// <summary>Plays an animation on her avatar (its sounds play when it starts: see AnimationSoundOnStart).</summary>
	private void PlayGestureWithSound(string name)
	{
		if (spriteView == null || featuresClosing)
		{
			return;
		}
		spriteView.PlayGesture(name);
	}

	/// <summary>When each idle/talking/thinking/listening animation last played a sound, so they don't on every switch.</summary>
	private readonly Dictionary<string, DateTime> baseSoundAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

	/// <summary>A base state plays its sound at most this often (they switch back and forth all the time).</summary>
	private static readonly TimeSpan BaseSoundEvery = TimeSpan.FromSeconds(30);

	/// <summary>
	/// An animation started on her avatar: one of its sounds, picked at random, plays with it (in her chats, with the
	/// soundboard on). Gestures every time; idle, talking, thinking and listening at most every 30 seconds.
	/// </summary>
	private void AnimationSoundOnStart(string name)
	{
		if (spriteView == null || featuresClosing || !settings.SoundboardEnabled || current == null || !current.IsCompanion)
		{
			return;
		}
		SpriteAnimation? animation = spriteView.Animations.FirstOrDefault((SpriteAnimation a) => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
		List<string> names = animation?.Meta.Sounds?.Where((string s) => s.Trim().Length > 0).ToList() ?? new List<string>();
		if (animation == null || names.Count == 0)
		{
			return;
		}
		if (animation.Kind != SpriteKind.Gesture)
		{
			if (baseSoundAt.TryGetValue(animation.Name, out DateTime last) && DateTime.UtcNow - last < BaseSoundEvery)
			{
				return;
			}
			baseSoundAt[animation.Name] = DateTime.UtcNow;
		}
		try
		{
			AquilaLocal.Companion.Sounds.SoundboardSet set = companion.Soundboard.Load();
			List<string> files = names
				.Select((string n) => set.Sounds.FirstOrDefault((AquilaLocal.Companion.Sounds.SoundEntry s) => string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase)))
				.Where((AquilaLocal.Companion.Sounds.SoundEntry? s) => s != null)
				.Select((AquilaLocal.Companion.Sounds.SoundEntry? s) => companion.Soundboard.PathOf(s!))
				.Where(File.Exists)
				.ToList();
			if (files.Count == 0)
			{
				return;
			}
			string pick = files[Random.Shared.Next(files.Count)];
			if (animation.Kind == SpriteKind.Gesture)
			{
				// Any of its sounds counts: she shouldn't play another of the same set on top.
				foreach (string f in files)
				{
					gestureSoundFiles.Add(f);
				}
			}
			_ = gestureSounds.PlayAsync(new[] { pick }, settings.SoundboardVolume);
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException || ex is UriFormatException)
		{
			Notice("Soundboard: " + ex.Message);
		}
	}

	/// <summary>The soundboard's names, for the animation editor's sound picker.</summary>
	private List<string> SoundboardNames()
	{
		try
		{
			return companion.Soundboard.Load().Sounds.Select((AquilaLocal.Companion.Sounds.SoundEntry s) => s.Name).ToList();
		}
		catch (Exception ex) when (ex is PersonaConfigException || ex is IOException || ex is UnauthorizedAccessException)
		{
			return new List<string>();
		}
	}
}
