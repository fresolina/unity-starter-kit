# Dialogue, speech and localization

A generic dialogue system in the kit: spoken lines with voice, branching conversations built in
the Inspector, and translation of every text the player sees. Doktor Joakim is the first game on
it; its hand-written dialogue (lines as `string` fields, a question menu in code, a screen-only
subtitle UI) is replaced by the kit's.

## Decisions

- **All text is written in English.** English is the source language of every game on the kit;
  every other language is a translation. Doktor Joakim's Swedish lines become its Swedish
  translation, and the game starts in Swedish by default.
- **The kit's own lightweight localization, not Unity's Localization package.** That package needs
  Addressables (a build step, WebGL and CI work, loading that is asynchronous) and has designers
  edit key tables instead of the line where it is used. Translations live in per-language tables:
  plain CSV files, which a spreadsheet or text editor opens and which diff well, not assets only
  the Inspector can edit.
- **Source text stays where it is used.** A `LocalizedText` field holds the English text and an id;
  the designer types the line in the Inspector as before. Translations are looked up by the id,
  or by the English text itself when there is none (the kit's code strings).
- **The kit ships English, Swedish and Simplified Chinese.** Chinese proves that a language
  without spaces, with its own fonts and slower reading, works end to end.
- **Two levels of authoring.** A `SpokenLine` is one line, played from code (cutscenes). A
  `Conversation` is branching talk built from steps in the Inspector.
- **A step list, not a node graph or a script language.** Read top to bottom like a screenplay,
  with choices nesting their own steps; it reuses the kit's TypePicker parts, conditions and
  actions.
- **Conversations are components**, like `ConfigurableInteractable`, so steps reach scene objects
  and conversation state saves through `Saveable`.
- **Coroutines**, so cutscene code reads `yield return Dialogue.Say(line)`.

## Localization

- `LocalizedText` (`[Serializable]`): an id and the English text. `Text` is the text in the current
  language, falling back to English; `Format(args)` fills `{0}` placeholders, so word order can
  differ per language. A text without an id is looked up by its English text, which is how the
  kit's code strings (`Localization.Tr("Volume")`) are translated.
- `StringTable`: one language's translations, read from a CSV `TextAsset` whose header row is
  `key,en,sv` (the last column names the language), each row after it the key, the English text it
  was translated from, and the translation. Parsed once per file and read again when Unity imports
  a CSV. The Editor writes it back sorted by key. A changed English line no longer matches its
  entry's English, so the translation counts as **outdated** and the English is shown until it is
  fixed.
- `LocalizationSettings` asset (the game's in `Resources/LocalizationSettings`, else the kit's):
  the languages offered (code, native name, reading speed, fonts) with their tables and voice
  banks, and the default language. The kit's own tables are always loaded under the game's, so a
  game can override any kit text.
- Settings (tab *Language*): *Text language*, *Voice language* (same as text, or one with voice),
  *Subtitles*, *Subtitle size*. *Voice volume* is under Audio. The text language defaults to the
  game's default language, else the system language when offered, else English.
- `Localization.Changed` refreshes the HUD, the menu (rebuilt) and the subtitles on screen.
- **Fonts.** A language lists fallback fonts, added to the kit panels' text settings while it is
  in use, and system font names tried when no font is bundled (Microsoft YaHei, PingFang SC, Noto
  Sans CJK SC for Chinese). A web build has no system fonts, so a game that ships Chinese to the
  web bundles a font.
- **Saved text saves the key**, not the shown string: `SaveDescription` and `SaveDisplayName` write
  the `LocalizedText`, so a game saved in Swedish loads into an English one in English.
- The kit's text is translatable: the menu's tabs, labels, tooltips, options and buttons, the HUD's
  key names, `Grab`'s "Pick up {0}" and "Drop {0}", interaction names, entry labels and hints,
  `ShowMessage`, `SetDescription`, and `Interactable`'s name and description. Fields that change
  from `string` to `LocalizedText` keep the old string hidden and move it over on load; reserialize
  the projects to finish the move.

## Speech

- `Speaker` asset: a translatable name, a name colour, an optional portrait.
- `DialogueActor` on a character's root: which speaker it is, its `Voice` audio source (spatial, at
  the head, so in VR the voice comes from the mouth; no distance rolloff, so a line is as loud
  from a far camera as up close), and any `ITalkAnimator` on it, told when a
  line starts (with the line's gesture) and ends. A speaker with no active actor in the scene, a
  narrator or the player's own character in first person, speaks through a flat 2D source.
- `SpokenLine` (`[Serializable]`): the speaker (empty: whoever plays it), a `LocalizedText`, and a
  gesture tag for the talk animation (Yell, Wave, Pain).
- Speech tags: directions for a text-to-speech voice in square brackets in a line's text
  (`[laughs]`, `[whispers]`), the most common form among TTS models. `SpeechTags.Strip` leaves them
  out of subtitles, options and the reading time, closing up the spaces around them; `\[` and `\]`
  show a bracket. The recording script keeps them.
- `VoiceBank` asset: one language's voice clips by line key, filled from its folder by file name
  (`goran.thanks.wav`).
- `Dialogue.Say(line, actor)` shows the subtitle, plays the voice and the talk animation, and waits:
  for the clip when voiced, else for the reading time (base plus per character, times the
  language's reading speed). The advance input (click, Space, Enter, gamepad South, VR trigger)
  skips the line. `Dialogue.Bark` does not wait and is cut off by a line that does.
- `DialogueRunner`: created on demand, or placed in the scene to tune timings and the view.

## Conversations

- `Conversation` component: the actor who speaks, the speaker who says the player's choices,
  conditions to start, and its steps.
- Steps, from the TypePicker's *Dialogue* menu: **Say**, **Choice**, **If**, **Do** (runs the kit's
  interaction actions), **Wait**, **End**. A choice option has a label, whether the player says it,
  conditions, what happens to it once chosen (keep, dim, hide), its own steps, and then: back to
  the choice, continue, or end. Games add waiting steps with `ComponentStep<T>`.
- Which options were chosen is saved; a conversation is not saved halfway.
- Started by the kit's `Talk` interaction, the *Dialogue/Start conversation* action, or
  `Conversation.Play()`. While it runs, gameplay input is blocked.

## View

`DialogueView` draws the subtitle box (name in the speaker's colour, the line, a continue mark)
and the choices, in UI Toolkit with `Dialogue.uss` on the kit's variables, so `UiTheme` skins it.
Choices are picked with the number keys, a gamepad, the mouse, taps, or in VR the controller
rays on a `VrPanelSurface`. A game can replace it through `IDialogueView`.

## Editor

- `LocalizedText` field: the text, the id, and per language whether it is translated, outdated or
  missing. `SpokenLine` on one row with a play button for its voice. Steps are labelled with a
  summary ("Göran: Hi, I need help…").
- **Dialogue window** (Window > Acurati Starter Kit > Dialogue): every text in the build scenes,
  prefabs and assets with its translations and voice; filters for missing, outdated and
  unvoiced; ids for texts that lack one; CSV export and import for translators; a recording script
  (key, speaker asset name, line, gesture; only lines said aloud) for voice actors and
  text-to-speech; voice banks filled from their folders.
- A preview language for play mode in the Editor.

## Doktor Joakim

| Before | After |
| --- | --- |
| `Npc` speaker name and colour | `Speaker` assets, a `DialogueActor` on each character; `Npc` is the talk animator |
| `string` lines on the chapters, arrival, examine points and tools | `SpokenLine` and `LocalizedText`, English, with the Swedish as translation |
| `Patient` questions and `Converse()` | a `Conversation` on the patient, its questions a choice that returns to itself |
| `TalkToPatient`, `JoakimSays`, `Exchange` | the kit's `Talk`; `Dialogue.Say` |
| `DialogueUi` | the kit's view; the countdown and end card stay as the game's `GameUi` |

Default language Swedish; Swedish voice can later play under English subtitles.

## Phases

1. Localization core, with EditMode tests.
2. Speech and the subtitle view.
3. Conversations, `Talk`, parts, saving; a talking character in the sample, in three languages.
4. The kit's own text translated, the field migration.
5. Doktor Joakim on the kit's system.
6. Later: conversation preview without play mode, typewriter text, mouth movement from voice
   volume, an adapter to Unity's Localization package for games that outgrow the tables.

## As built

- Fields that were strings in the kit (names, descriptions, labels, hints, messages, the menu
  title, the save buttons) are `LocalizedText`s under their old names; the old string stays as a
  hidden `[FormerlySerializedAs]` field, moved over on load. The old string always wins: the text
  holds only its default (an entry's "Use") in a file saved before the change. Prefab overrides of
  those fields still name the string, and Unity drops them on the next save, so *Tools > Acurati
  Starter Kit > Upgrade Texts* points them at `._text` before saving every prefab, scene and asset
  that holds texts.
- `LocalizationSource` adds a scene's own tables (the sample's) between the game's and the kit's.
- The kit's Chinese uses the system's fonts (Microsoft YaHei on Windows); a web build needs a
  bundled one.
