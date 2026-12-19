using System;
using System.Collections.Generic;

namespace Refii.Text;

/// <summary>
/// OUR OWN WORDS, in every language the games ship. A row, notice or page of Refii's that the game's text
/// banks have no line for names a <c>REFII_*</c> key; the key is looked up here AFTER the running book, so a
/// line the game has always wins and none of the game's keys is ever restated (no row here starts with the
/// game's <c>GUI_</c>). A culture this table does not state reads en-uk, the game's own fallback
/// (<c>cultures.txt</c>: every row falls back to en-uk); a key it does not know is drawn as written.
/// </summary>
/// <remarks>
/// <para>Two tables, because the titles word things apart: <see cref="Shared"/> holds the shell's words
/// (the owner tag, the page counter, the host book's rows, the PC settings pages' prompts), each title its
/// own (<see cref="Fable2"/>, <see cref="Fable3"/>), stated on its <see cref="Refii.Core.Engine_Title"/>.
/// The title's table is asked first.</para>
/// <para>The cultures are the games' language folders across the pressings: en-uk, fr-fr, de-de, it-it,
/// es-es, ru-ru, pl-pl, cs-cz, sk-sk, hu-hu, ja-jp, ko-kr, zh-cht. Both titles' sk-sk books are the cs-cz
/// text word for word (Fable 3's file is byte-identical; Fable 2's strings are), so sk-sk says the Czech.
/// The wording follows each language's own book: "Hrdina" / "Bohater" / "Hős" / "영웅" / "英雄" for the
/// Hero, the books' Save and Quit forms (cs "Uložit a ukončit", pl "Zapisz i zakończ", hu "Mentés és
/// kilépés", ko "저장하고 끝내기", zh "儲存並結束"), and their address (cs and hu say "ty", ko is polite,
/// zh says 您).</para>
/// <para>Pure: the culture in force is <see cref="Engine_GameCulture.Current"/> unless one is given, so the
/// rules are held by tests.</para>
/// </remarks>
public static class Engine_OwnWords
{
	/// <summary>The cultures every row states, in this order.</summary>
	public static readonly IReadOnlyList<string> Cultures = new[]
	{
		"en-uk", "fr-fr", "de-de", "it-it", "es-es", "ru-ru", "pl-pl", "cs-cz", "sk-sk", "hu-hu", "ja-jp", "ko-kr",
		"zh-cht",
	};

	/// <summary>One key's line per culture (<see cref="Cultures"/>).</summary>
	public sealed class Table
	{
		private readonly Dictionary<string, Dictionary<string, string>> _rows = new(StringComparer.Ordinal);

		/// <summary>The keys, in the order they were stated.</summary>
		public List<string> Keys { get; } = new();

		/// <summary>
		/// A key and its line in en-uk, fr-fr, de-de, it-it, es-es, ru-ru, pl-pl, cs-cz, hu-hu, ja-jp, ko-kr,
		/// zh-cht; sk-sk is the cs-cz line (the books' own practice).
		/// </summary>
		public Table Add(string key, string en, string fr, string de, string it, string es, string ru, string pl,
			string cs, string hu, string ja, string ko, string zh)
		{
			_rows[key] = new Dictionary<string, string>(StringComparer.Ordinal)
			{
				["en-uk"] = en, ["fr-fr"] = fr, ["de-de"] = de, ["it-it"] = it, ["es-es"] = es, ["ru-ru"] = ru,
				["pl-pl"] = pl, ["cs-cz"] = cs, ["sk-sk"] = cs, ["hu-hu"] = hu, ["ja-jp"] = ja, ["ko-kr"] = ko,
				["zh-cht"] = zh,
			};
			Keys.Add(key);
			return this;
		}

		/// <summary>The key's line in exactly <paramref name="culture"/>, or null.</summary>
		public string? Get(string key, string culture) =>
			_rows.TryGetValue(key, out Dictionary<string, string>? lines) && lines.TryGetValue(culture, out string? line)
				? line
				: null;

		public bool Has(string key) => _rows.ContainsKey(key);
	}

	/// <summary>
	/// <paramref name="key"/> in <paramref name="culture"/> (the one in force when null), from the active title's
	/// table then <see cref="Shared"/>; the culture's own line, else en-uk's; null for a key neither knows.
	/// </summary>
	public static string? Find(string? key, string? culture = null)
	{
		if (string.IsNullOrEmpty(key) || !key.StartsWith(KeyPrefix, StringComparison.Ordinal))
		{
			return null;
		}

		string code = CultureOf(culture ?? Engine_GameCulture.Current);
		foreach (Table table in new[] { Refii.Core.Engine_Title.Active.OwnWords, Shared })
		{
			if (table.Has(key))
			{
				return table.Get(key, code) ?? table.Get(key, Engine_GameCulture.Fallback);
			}
		}

		return null;
	}

	/// <summary><paramref name="key"/>'s line, or the key as written when no table knows it.</summary>
	public static string Say(string key) => Find(key) ?? key;

	/// <summary>The line with <c>{0}</c>, <c>{1}</c> … filled (invariant culture).</summary>
	public static string Say(string key, params object[] args) =>
		string.Format(System.Globalization.CultureInfo.InvariantCulture, Say(key), args);

	/// <summary>Every key of ours starts so; none of the game's does.</summary>
	public const string KeyPrefix = "REFII_";

	/// <summary>
	/// The table's culture for a culture code in force: a folder code it states (<c>cs-cz</c>), else the one
	/// that shares its language (<c>fr</c>, <c>de-at</c> → <c>fr-fr</c>, <c>de-de</c>; <c>cz</c>, the
	/// cultures list's own spelling, → <c>cs-cz</c>; <c>ja</c> → <c>ja-jp</c>), else en-uk.
	/// </summary>
	public static string CultureOf(string? culture)
	{
		string? code = Engine_GameCulture.Normalize(culture);
		if (code is null)
		{
			return Engine_GameCulture.Fallback;
		}

		foreach (string stated in Cultures)
		{
			if (stated == code)
			{
				return stated;
			}
		}

		if (code.StartsWith("zh", StringComparison.Ordinal))
		{
			// Only the traditional script is stated; zh-chs falls back as cultures.txt says (en-uk).
			return code is "zh-cht" or "zh-tw" or "zh-hk" ? "zh-cht" : Engine_GameCulture.Fallback;
		}

		string language = code.Length >= 2 ? code[..2] : code;
		if (language == "cz")
		{
			language = "cs";
		}

		foreach (string stated in Cultures)
		{
			if (stated.StartsWith(language + "-", StringComparison.Ordinal))
			{
				return stated;
			}
		}

		return Engine_GameCulture.Fallback;
	}

	/// <summary>The shell's words, both titles.</summary>
	public static readonly Table Shared = new Table()
		.Add("REFII_PLAYER_1", "Player 1", "Joueur 1", "Spieler 1", "Giocatore 1", "Jugador 1", "Игрок 1", "Gracz 1",
			"Hráč 1", "1-es játékos", "プレイヤー 1", "플레이어 1", "玩家 1")
		.Add("REFII_PLAYER_2", "Player 2", "Joueur 2", "Spieler 2", "Giocatore 2", "Jugador 2", "Игрок 2", "Gracz 2",
			"Hráč 2", "2-es játékos", "プレイヤー 2", "플레이어 2", "玩家 2")
		// The achievements page per hero, with the profile total and the partner's (Engine_UiAchievementPage).
		.Add("REFII_ACH_THIS_HERO", "This hero: {0} of {1} unlocked", "Ce héros : {0} sur {1} débloqués",
			"Dieser Held: {0} von {1} freigeschaltet", "Questo eroe: {0} su {1} sbloccati", "Este héroe: {0} de {1} desbloqueados",
			"Этот герой: открыто {0} из {1}", "Ten bohater: odblokowano {0} z {1}", "Tento hrdina: odemčeno {0} z {1}",
			"Ez a hős: {0} / {1} feloldva", "このヒーロー: {1}個中{0}個解除", "이 영웅: {1}개 중 {0}개 달성", "此英雄：已解鎖 {0}/{1}")
		.Add("REFII_ACH_PARTNER_HERO", "Partner's hero: {0} of {1} unlocked", "Héros du partenaire : {0} sur {1} débloqués",
			"Held des Partners: {0} von {1} freigeschaltet", "Eroe del compagno: {0} su {1} sbloccati",
			"Héroe del compañero: {0} de {1} desbloqueados", "Герой напарника: открыто {0} из {1}",
			"Bohater partnera: odblokowano {0} z {1}", "Hrdina spoluhráče: odemčeno {0} z {1}", "A társ hőse: {0} / {1} feloldva",
			"相棒のヒーロー: {1}個中{0}個解除", "동료의 영웅: {1}개 중 {0}개 달성", "夥伴的英雄：已解鎖 {0}/{1}")
		.Add("REFII_ACH_GAMERSCORE", "{0} of {1} gamerscore", "{0} sur {1} points de succès", "{0} von {1} Gamerscore",
			"{0} su {1} punti obiettivo", "{0} de {1} de puntuación de jugador", "{0} из {1} очков игрока",
			"{0} z {1} punktów gracza", "{0} z {1} bodů hráče", "{0} / {1} játékospont", "ゲーマースコア {1}中{0}",
			"게이머 점수 {1} 중 {0}", "玩家點數 {0}/{1}")
		.Add("REFII_ACH_PROFILE_TOTAL", "On this profile: {0} of {1}", "Sur ce profil : {0} sur {1}", "In diesem Profil: {0} von {1}",
			"In questo profilo: {0} su {1}", "En este perfil: {0} de {1}", "В этом профиле: {0} из {1}", "W tym profilu: {0} z {1}",
			"V tomto profilu: {0} z {1}", "Ebben a profilban: {0} / {1}", "このプロフィール: {1}中{0}", "이 프로필: {1} 중 {0}",
			"此設定檔：{0}/{1}")
		.Add("REFII_ACH_PARTNER_PROFILE", "On their profile: {0} of {1}", "Sur son profil : {0} sur {1}",
			"In seinem Profil: {0} von {1}", "Nel suo profilo: {0} su {1}", "En su perfil: {0} de {1}", "В его профиле: {0} из {1}",
			"W jego profilu: {0} z {1}", "V jeho profilu: {0} z {1}", "Az ő profiljában: {0} / {1}", "相手のプロフィール: {1}中{0}",
			"상대 프로필: {1} 중 {0}", "對方的設定檔：{0}/{1}")
		.Add("REFII_ACH_SHOW_PARTNER", "Partner's Hero", "Héros du partenaire", "Held des Partners", "Eroe del compagno",
			"Héroe del compañero", "Герой напарника", "Bohater partnera", "Hrdina spoluhráče", "A társ hőse", "相棒のヒーロー",
			"동료의 영웅", "夥伴的英雄")
		.Add("REFII_ACH_SHOW_OWN", "Your Hero", "Votre héros", "Dein Held", "Il tuo eroe", "Tu héroe", "Твой герой",
			"Twój bohater", "Tvůj hrdina", "A hősöd", "あなたのヒーロー", "당신의 영웅", "您的英雄")
		// Fable 3's achievements page and another player's card (Fable3AchievementsPage, Fable3GamerCard); the
		// tally lines above are the one wording both titles' pages use (Engine_UiAchievementPage.TallyLines).
		.Add("REFII_ACH_THEIR_HERO", "Their hero: {0} of {1} unlocked", "Son héros : {0} sur {1} débloqués",
			"Sein Held: {0} von {1} freigeschaltet", "Il suo eroe: {0} su {1} sbloccati", "Su héroe: {0} de {1} desbloqueados",
			"Его герой: открыто {0} из {1}", "Jego bohater: odblokowano {0} z {1}", "Jeho hrdina: odemčeno {0} z {1}",
			"Hőse: {0} / {1} feloldva", "相手のヒーロー: {1}個中{0}個解除", "상대 영웅: {1}개 중 {0}개 달성", "對方的英雄：已解鎖 {0}/{1}")
		.Add("REFII_ACH_UNLOCKED", "Unlocked", "Débloqué", "Freigeschaltet", "Sbloccato", "Desbloqueado", "Открыто",
			"Odblokowano", "Odemčeno", "Feloldva", "解除済み", "달성함", "已解鎖")
		.Add("REFII_ACH_UNLOCKED_ON", "Unlocked {0}", "Débloqué le {0}", "Freigeschaltet am {0}", "Sbloccato il {0}",
			"Desbloqueado el {0}", "Открыто {0}", "Odblokowano {0}", "Odemčeno {0}", "Feloldva: {0}", "{0}に解除",
			"{0}에 달성함", "於 {0} 解鎖")
		.Add("REFII_ACH_LOCKED", "Locked", "Verrouillé", "Gesperrt", "Bloccato", "Bloqueado", "Закрыто", "Zablokowane",
			"Zamčeno", "Zárolva", "未解除", "잠김", "未解鎖")
		.Add("REFII_ACH_NOT_READY", "The achievement list has not been read yet.", "La liste des succès n'a pas encore été lue.",
			"Die Erfolgsliste wurde noch nicht gelesen.", "L'elenco degli obiettivi non è ancora stato letto.",
			"La lista de logros aún no se ha leído.", "Список достижений ещё не прочитан.",
			"Lista osiągnięć nie została jeszcze wczytana.", "Seznam úspěchů ještě nebyl načten.",
			"A teljesítménylista még nincs beolvasva.", "実績リストはまだ読み込まれていません。",
			"도전 과제 목록을 아직 읽지 못했습니다.", "尚未讀取成就清單。")
		.Add("REFII_ACH_NUMBERED", "Achievement {0}", "Succès {0}", "Erfolg {0}", "Obiettivo {0}", "Logro {0}",
			"Достижение {0}", "Osiągnięcie {0}", "Úspěch {0}", "{0}. teljesítmény", "実績 {0}", "도전 과제 {0}", "成就 {0}")
		.Add("REFII_ACH_VIEW", "View Achievements", "Voir les succès", "Erfolge ansehen", "Visualizza obiettivi", "Ver logros",
			"Просмотреть достижения", "Pokaż osiągnięcia", "Zobrazit úspěchy", "Teljesítmények megtekintése", "実績を見る",
			"도전 과제 보기", "檢視成就")
		.Add("REFII_ACH_NONE_SHARED", "Their achievements have not arrived.", "Ses succès ne sont pas encore arrivés.",
			"Seine Erfolge sind noch nicht eingetroffen.", "I suoi obiettivi non sono ancora arrivati.",
			"Sus logros aún no han llegado.", "Его достижения ещё не получены.", "Jego osiągnięcia jeszcze nie dotarły.",
			"Jeho úspěchy zatím nedorazily.", "A teljesítményei még nem érkeztek meg.", "相手の実績はまだ届いていません。",
			"상대의 도전 과제가 아직 도착하지 않았습니다.", "尚未收到對方的成就。")
		// The joining player's choice of the save their hero comes from (Engine_HeroSaveChoice).
		.Add("REFII_SELECT", "Select", "Sélectionner", "Auswählen", "Seleziona", "Seleccionar", "Выбрать", "Wybierz",
			"Vybrat", "Kiválasztás", "決定", "선택", "選擇")
		.Add("REFII_CHOOSE_HERO", "Choose Your Hero", "Choisissez votre héros", "Wähle deinen Helden", "Scegli il tuo eroe",
			"Elige a tu héroe", "Выберите героя", "Wybierz bohatera", "Vyber si hrdinu", "Válaszd ki a hősödet",
			"ヒーローを選択", "영웅을 선택하십시오", "選擇您的英雄")
		.Add("REFII_CANCEL", "Cancel", "Annuler", "Abbrechen", "Annulla", "Cancelar", "Отмена", "Anuluj", "Zrušit",
			"Mégse", "キャンセル", "취소", "取消")
		.Add("REFII_NEW_HERO", "New Hero", "Nouveau héros", "Neuer Held", "Nuovo eroe", "Nuevo héroe", "Новый герой",
			"Nowy bohater", "Nový hrdina", "Új hős", "新しいヒーロー", "새 영웅", "新英雄")
		.Add("REFII_NEW_HERO_SAVED", "A new hero, with a save of their own.", "Un nouveau héros, avec sa propre sauvegarde.",
			"Ein neuer Held mit eigenem Spielstand.", "Un nuovo eroe, con un salvataggio tutto suo.",
			"Un héroe nuevo, con su propia partida guardada.", "Новый герой со своим сохранением.",
			"Nowy bohater z własnym zapisem gry.", "Nový hrdina s vlastní uloženou hrou.", "Új hős, saját mentéssel.",
			"専用のセーブデータを持つ新しいヒーロー。", "자신만의 저장 파일을 가진 새 영웅입니다.", "擁有專屬存檔的新英雄。")
		.Add("REFII_NEW_HERO_UNSAVED", "A new hero. This profile has no free save slot, so this hero is not saved.",
			"Un nouveau héros. Ce profil n'a plus d'emplacement de sauvegarde libre : ce héros ne sera pas sauvegardé.",
			"Ein neuer Held. Dieses Profil hat keinen freien Speicherplatz, daher wird dieser Held nicht gespeichert.",
			"Un nuovo eroe. Questo profilo non ha slot di salvataggio liberi: questo eroe non verrà salvato.",
			"Un héroe nuevo. Este perfil no tiene ranuras de guardado libres, así que este héroe no se guardará.",
			"Новый герой. В этом профиле нет свободных ячеек сохранения, поэтому герой не будет сохранён.",
			"Nowy bohater. Ten profil nie ma wolnego miejsca na zapis, więc ten bohater nie zostanie zapisany.",
			"Nový hrdina. Tento profil nemá volnou pozici pro uložení, takže se tento hrdina neuloží.",
			"Új hős. Ebben a profilban nincs szabad mentési hely, ezért ez a hős nem lesz elmentve.",
			"新しいヒーロー。このプロフィールには空きセーブ枠がないため、このヒーローは保存されません。",
			"새 영웅입니다. 이 프로필에는 빈 저장 공간이 없으므로 이 영웅은 저장되지 않습니다.",
			"新英雄。此設定檔沒有空的存檔欄位，因此不會儲存此英雄。")
		// A save's summary lines when the title's own words for them are not in its book.
		.Add("REFII_SAVE_TIME_PLAYED", "Time played: {0} hours", "Temps de jeu : {0} heures", "Spielzeit: {0} Stunden",
			"Tempo di gioco: {0} ore", "Tiempo jugado: {0} horas", "Время в игре: {0} ч", "Czas gry: {0} godz.",
			"Odehraný čas: {0} h", "Játékidő: {0} óra", "プレイ時間: {0} 時間", "플레이 시간: {0}시간", "遊戲時間：{0} 小時")
		.Add("REFII_SAVE_RELATIONSHIPS", "Relationships: {0}", "Relations : {0}", "Beziehungen: {0}", "Relazioni: {0}",
			"Relaciones: {0}", "Отношения: {0}", "Związki: {0}", "Vztahy: {0}", "Kapcsolatok: {0}", "関係: {0}", "관계: {0}",
			"關係：{0}")
		.Add("REFII_PAGE_OF", "Page {0} / {1}", "Page {0} / {1}", "Seite {0} / {1}", "Pagina {0} / {1}",
			"Página {0} / {1}", "Страница {0} / {1}", "Strona {0} / {1}", "Strana {0} / {1}", "{0}. / {1} oldal",
			"ページ {0} / {1}", "페이지 {0} / {1}", "第 {0} / {1} 頁")
		.Add("REFII_QUIT_TO_DESKTOP", "Quit to Desktop", "Quitter vers le bureau", "Zum Desktop beenden",
			"Esci al desktop", "Salir al escritorio", "Выйти на рабочий стол", "Wyjdź do pulpitu", "Ukončit na plochu",
			"Kilépés az asztalra", "デスクトップに戻る", "바탕 화면으로 끝내기", "結束並返回桌面")
		.Add("REFII_ACHIEVEMENTS", "Achievements", "Succès", "Erfolge", "Obiettivi", "Logros", "Достижения",
			"Osiągnięcia", "Úspěchy", "Teljesítmények", "実績", "도전 과제", "成就")
		.Add("REFII_MULTIPLAYER", "Multiplayer", "Multijoueur", "Mehrspieler", "Multigiocatore", "Multijugador",
			"Сетевая игра", "Gra wieloosobowa", "Hra více hráčů", "Többjátékos mód", "マルチプレイ", "멀티플레이어",
			"多人遊戲")
		.Add("REFII_MODS", "Mods", "Mods", "Mods", "Mod", "Mods", "Моды", "Mody", "Módy", "Modok", "MOD", "모드", "模組")
		.Add("REFII_ACTIVE_MODS", "Active Mods", "Mods actifs", "Aktive Mods", "Mod attive", "Mods activos",
			"Активные моды", "Aktywne mody", "Aktivní módy", "Aktív modok", "有効な MOD", "활성 모드", "啟用的模組")
		.Add("REFII_CONTINUE", "Continue", "Continuer", "Weiter", "Continua", "Continuar", "Продолжить", "Kontynuuj",
			"Pokračovat", "Folytatás", "続ける", "계속하기", "繼續")
		.Add("REFII_BACK", "Back", "Retour", "Zurück", "Indietro", "Atrás", "Назад", "Wstecz", "Zpět", "Vissza", "戻る",
			"뒤로", "返回")
		.Add("REFII_OPEN", "Open", "Ouvrir", "Öffnen", "Apri", "Abrir", "Открыть", "Otwórz", "Otevřít", "Megnyitás",
			"開く", "열기", "開啟")
		.Add("REFII_SAVE", "Save", "Sauvegarder", "Speichern", "Salva", "Guardar", "Сохранить", "Zapisz", "Uložit",
			"Mentés", "セーブ", "저장", "儲存")
		.Add("REFII_CHANGE", "Change", "Modifier", "Ändern", "Modifica", "Cambiar", "Изменить", "Zmień", "Změnit",
			"Módosítás", "変更", "변경", "變更")
		.Add("REFII_PRESS_AN_INPUT", "Press an input...", "Appuyez sur une touche...", "Taste drücken...",
			"Premi un tasto...", "Pulsa una tecla...", "Нажмите клавишу или кнопку...", "Naciśnij klawisz lub przycisk...",
			"Stiskni klávesu nebo tlačítko...", "Nyomj meg egy gombot...", "キーかボタンを押してください...",
			"키나 버튼을 누르십시오...", "請按下按鍵或按鈕...")
		.Add("REFII_MODS_IN_SAVE", "Mods in this save", "Mods de cette sauvegarde", "Mods in diesem Spielstand",
			"Mod in questo salvataggio", "Mods de esta partida guardada", "Моды в этом сохранении", "Mody w tym zapisie",
			"Módy v této uložené pozici", "Modok ebben a mentésben", "このセーブデータの MOD", "이 저장 파일의 모드",
			"此存檔的模組")
		.Add("REFII_MODS_SAVE_MADE_WITH", "This save was made with these mods:",
			"Cette sauvegarde a été créée avec ces mods :", "Dieser Spielstand wurde mit diesen Mods erstellt:",
			"Questo salvataggio è stato creato con queste mod:", "Esta partida se guardó con estos mods:",
			"Это сохранение сделано с этими модами:", "Ten zapis utworzono z tymi modami:",
			"Tato pozice byla uložena s těmito módy:", "Ez a mentés ezekkel a modokkal készült:",
			"このセーブデータは次の MOD で作成されました:", "이 저장 파일은 다음 모드로 만들어졌습니다:",
			"此存檔是以下列模組建立的：")
		.Add("REFII_MODS_NOT_ENABLED", " — not enabled, its items are left out",
			" — non activé, ses objets sont laissés de côté", " — nicht aktiviert, seine Gegenstände werden ausgelassen",
			" — non attiva, i suoi oggetti vengono esclusi", " — no activado, sus objetos se omiten",
			" — не включён, его предметы не загружаются", " — niewłączony, jego przedmioty są pomijane",
			" — není zapnutý, jeho předměty se vynechají", " — nincs bekapcsolva, a tárgyai kimaradnak",
			" — 無効: この MOD のアイテムは除外されます", " — 사용 안 함: 이 모드의 아이템은 제외됩니다",
			" — 未啟用，其物品將被略過")
		.Add("REFII_MODS_KEPT_FOR_LATER",
			"What a mod not enabled left in the save is kept with it and comes back when that mod is enabled again.",
			"Ce qu'un mod non activé a laissé dans la sauvegarde y est conservé et revient quand ce mod est de nouveau activé.",
			"Was ein nicht aktivierter Mod im Spielstand hinterlassen hat, bleibt darin erhalten und kehrt zurück, sobald der Mod wieder aktiviert wird.",
			"Ciò che una mod non attiva ha lasciato nel salvataggio viene conservato e ritorna quando la mod viene riattivata.",
			"Lo que un mod no activado dejó en la partida se conserva en ella y vuelve cuando ese mod se activa de nuevo.",
			"То, что невключённый мод оставил в сохранении, хранится в нём и вернётся, когда мод снова будет включён.",
			"To, co niewłączony mod zostawił w zapisie, jest w nim przechowywane i wróci po ponownym włączeniu tego moda.",
			"Co nezapnutý mód zanechal v uložené pozici, v ní zůstává a vrátí se, až ten mód znovu zapneš.",
			"Amit egy be nem kapcsolt mod a mentésben hagyott, az megmarad, és visszatér, amikor újra bekapcsolod azt a modot.",
			"無効な MOD がセーブデータに残したものは保持され、その MOD を再び有効にすると戻ります。",
			"사용하지 않는 모드가 저장 파일에 남긴 것은 보존되며, 그 모드를 다시 사용하면 되돌아옵니다.",
			"未啟用的模組在存檔中留下的內容會被保留，再次啟用該模組時即會恢復。")
		.Add("REFII_MP_FRIENDS", "Friends", "Amis", "Freunde", "Amici", "Amigos", "Друзья", "Znajomi", "Přátelé",
			"Barátok", "フレンド", "친구", "好友")
		.Add("REFII_MP_FRIEND_REQUESTS", "Friend Requests", "Demandes d'ami", "Freundschaftsanfragen",
			"Richieste di amicizia", "Solicitudes de amistad", "Запросы в друзья", "Prośby o dodanie do znajomych",
			"Žádosti o přátelství", "Barátkérelmek", "フレンドリクエスト", "친구 요청", "好友請求")
		.Add("REFII_MP_INVITATIONS", "Invitations", "Invitations", "Einladungen", "Inviti", "Invitaciones",
			"Приглашения", "Zaproszenia", "Pozvánky", "Meghívások", "招待", "초대", "邀請")
		.Add("REFII_MP_GAMES", "Games", "Parties", "Spiele", "Partite", "Partidas", "Игры", "Gry", "Hry", "Játékok",
			"ゲーム", "게임", "遊戲")
		.Add("REFII_MP_PLAYERS",
			"Players Online",
			"Joueurs en ligne",
			"Spieler online",
			"Giocatori online",
			"Jugadores en línea",
			"Игроки в сети",
			"Gracze online",
			"Hráči online",
			"Online játékosok",
			"オンラインのプレイヤー",
			"온라인 플레이어",
			"線上玩家")
		.Add("REFII_MP_NO_PLAYERS",
			"No Other Players",
			"Aucun autre joueur",
			"Keine anderen Spieler",
			"Nessun altro giocatore",
			"Ningún otro jugador",
			"Нет других игроков",
			"Brak innych graczy",
			"Žádní další hráči",
			"Nincs más játékos",
			"他のプレイヤーはいません",
			"다른 플레이어 없음",
			"沒有其他玩家")
		.Add("REFII_MP_ABOUT_PLAYERS",
			"Other players online now: {0}\n\nAdd them as friends, or ask to join the ones in a game.",
			"Autres joueurs en ligne : {0}\n\nAjoutez-les en amis, ou demandez à rejoindre ceux qui sont en jeu.",
			"Andere Spieler online: {0}\n\nFüge sie als Freunde hinzu oder frage die, die im Spiel sind, ob du beitreten darfst.",
			"Altri giocatori online: {0}\n\nAggiungili agli amici o chiedi di unirti a chi è in partita.",
			"Otros jugadores en línea: {0}\n\nAgrégalos como amigos o pide unirte a los que están en una partida.",
			"Других игроков в сети: {0}\n\nДобавляйте их в друзья или проситесь к тем, кто в игре.",
			"Inni gracze online: {0}\n\nDodaj ich do znajomych albo poproś o dołączenie do tych, którzy są w grze.",
			"Další hráči online: {0}\n\nPřidej si je mezi přátele, nebo požádej o připojení k těm, kteří jsou ve hře.",
			"Más játékosok online: {0}\n\nVedd fel őket barátnak, vagy kérd, hogy csatlakozhass azokhoz, akik játékban vannak.",
			"他のオンラインプレイヤー: {0}\n\nフレンドに追加するか、ゲーム中のプレイヤーに参加をリクエストできます。",
			"온라인인 다른 플레이어: {0}\n\n친구로 추가하거나, 게임 중인 플레이어에게 참가를 요청하십시오.",
			"其他線上玩家：{0}\n\n您可以將他們加為好友，或請求加入正在遊戲中的玩家。")
		.Add("REFII_MP_NONE_PLAYERS",
			"Nobody else has been found yet.\n\nPlayers appear here on their own.",
			"Personne d'autre n'a encore été trouvé.\n\nLes joueurs apparaissent ici d'eux-mêmes.",
			"Es wurde noch niemand gefunden.\n\nSpieler erscheinen hier von selbst.",
			"Non è stato ancora trovato nessun altro.\n\nI giocatori compaiono qui da soli.",
			"Aún no se ha encontrado a nadie más.\n\nLos jugadores aparecen aquí solos.",
			"Пока никого не найдено.\n\nИгроки появляются здесь сами.",
			"Nikogo jeszcze nie znaleziono.\n\nGracze pojawiają się tu sami.",
			"Zatím nebyl nikdo nalezen.\n\nHráči se tu objeví sami.",
			"Még senki mást nem találtunk.\n\nA játékosok maguktól megjelennek itt.",
			"まだ他のプレイヤーは見つかっていません。\n\nプレイヤーは自動的にここへ表示されます。",
			"아직 다른 플레이어를 찾지 못했습니다.\n\n플레이어는 저절로 여기에 표시됩니다.",
			"尚未找到其他玩家。\n\n玩家會自動出現在這裡。")
		.Add("REFII_MP_NONE_PLAYERS_OFF",
			"RexNet is off, so no players can be found.\n\nTurn it on in the launcher's RexNet settings.",
			"RexNet est désactivé : aucun joueur ne peut être trouvé.\n\nActivez-le dans les paramètres RexNet du lanceur.",
			"RexNet ist aus, daher können keine Spieler gefunden werden.\n\nSchalte es in den RexNet-Einstellungen des Launchers ein.",
			"RexNet è disattivato, quindi non è possibile trovare giocatori.\n\nAttivalo nelle impostazioni RexNet del launcher.",
			"RexNet está desactivado, así que no se puede encontrar a ningún jugador.\n\nActívalo en los ajustes de RexNet del lanzador.",
			"RexNet выключен, поэтому игроков не найти.\n\nВключите его в настройках RexNet в лаунчере.",
			"RexNet jest wyłączony, więc nie można znaleźć graczy.\n\nWłącz go w ustawieniach RexNet w launcherze.",
			"RexNet je vypnutý, takže nelze najít žádné hráče.\n\nZapni ho v nastavení RexNet ve spouštěči.",
			"A RexNet ki van kapcsolva, ezért nem találhatók játékosok.\n\nKapcsold be az indító RexNet-beállításaiban.",
			"RexNet がオフのため、プレイヤーを探せません。\n\nランチャーの RexNet 設定でオンにしてください。",
			"RexNet이 꺼져 있어 플레이어를 찾을 수 없습니다.\n\n런처의 RexNet 설정에서 켜십시오.",
			"RexNet 已關閉，因此無法尋找玩家。\n\n請在啟動器的 RexNet 設定中開啟。")
		.Add("REFII_MP_ADD_AS_FRIEND",
			"Add as friend",
			"Ajouter en ami",
			"Als Freund hinzufügen",
			"Aggiungi agli amici",
			"Agregar como amigo",
			"Добавить в друзья",
			"Dodaj do znajomych",
			"Přidat mezi přátele",
			"Felvétel barátnak",
			"フレンドに追加",
			"친구로 추가",
			"加為好友")
		.Add("REFII_MP_ABOUT_ADD_FRIEND",
			"A sends {0} a friend request.",
			"A envoie une demande d'ami à {0}.",
			"A schickt {0} eine Freundschaftsanfrage.",
			"A invia una richiesta di amicizia a {0}.",
			"A envía una solicitud de amistad a {0}.",
			"A — отправить запрос в друзья игроку {0}.",
			"A wysyła prośbę o dodanie do znajomych do gracza {0}.",
			"A pošle žádost o přátelství hráči {0}.",
			"Az A barátkérelmet küld neki: {0}.",
			"A で {0} にフレンドリクエストを送ります。",
			"A를 누르면 {0} 님에게 친구 요청을 보냅니다.",
			"按 A 向 {0} 傳送好友請求。")
		.Add("REFII_MP_REQUEST_LOOKING",
			"Looking for {0}.\n\nYour friend request is delivered as soon as they can be reached.",
			"Recherche de {0} en cours.\n\nVotre demande d'ami sera remise dès que ce joueur sera joignable.",
			"{0} wird gesucht.\n\nDeine Freundschaftsanfrage wird zugestellt, sobald der Spieler erreichbar ist.",
			"Ricerca di {0} in corso.\n\nLa tua richiesta di amicizia verrà consegnata appena il giocatore sarà raggiungibile.",
			"Buscando a {0}.\n\nTu solicitud de amistad se entregará en cuanto se le pueda localizar.",
			"Ищем игрока {0}.\n\nЗапрос в друзья будет доставлен, как только с ним появится связь.",
			"Szukamy gracza {0}.\n\nProśba o dodanie do znajomych dotrze, gdy tylko będzie osiągalny.",
			"Hledáme hráče {0}.\n\nŽádost o přátelství bude doručena, jakmile bude dostupný.",
			"Keresés: {0}.\n\nA barátkérelmed megérkezik, amint elérhető lesz.",
			"{0} を探しています。\n\n接続でき次第、フレンドリクエストが届きます。",
			"{0} 님을 찾고 있습니다.\n\n연결되는 대로 친구 요청이 전달됩니다.",
			"正在尋找 {0}。\n\n一旦能聯絡到對方，就會送達您的好友請求。")
		.Add("REFII_MP_COPY_INVITE",
			"Copy invite",
			"Copier l'invitation",
			"Einladung kopieren",
			"Copia invito",
			"Copiar invitación",
			"Скопировать приглашение",
			"Kopiuj zaproszenie",
			"Kopírovat pozvánku",
			"Meghívó másolása",
			"招待をコピー",
			"초대 복사",
			"複製邀請")
		.Add("REFII_MP_ABOUT_COPY_INVITE",
			"A copies an invitation to your game.\n\nSend it to someone: they join by copying it and choosing Paste invite.",
			"A copie une invitation à votre partie.\n\nEnvoyez-la à quelqu'un : pour vous rejoindre, il la copie et choisit Coller l'invitation.",
			"A kopiert eine Einladung zu deinem Spiel.\n\nSchicke sie jemandem: Er tritt bei, indem er sie kopiert und Einladung einfügen wählt.",
			"A copia un invito alla tua partita.\n\nInvialo a qualcuno: si unirà copiandolo e scegliendo Incolla invito.",
			"A copia una invitación a tu partida.\n\nEnvíasela a alguien: se unirá copiándola y eligiendo Pegar invitación.",
			"A — скопировать приглашение в вашу игру.\n\nОтправьте его кому-нибудь: чтобы войти, нужно скопировать его и выбрать «Вставить приглашение».",
			"A kopiuje zaproszenie do twojej gry.\n\nWyślij je komuś: dołączy, kopiując je i wybierając Wklej zaproszenie.",
			"A zkopíruje pozvánku do tvé hry.\n\nPošli ji někomu: připojí se tak, že ji zkopíruje a zvolí Vložit pozvánku.",
			"Az A a játékodba szóló meghívót másol.\n\nKüldd el valakinek: kimásolja, majd a Meghívó beillesztése sort választja, és csatlakozik.",
			"A でこのゲームへの招待をコピーします。\n\n相手に送ってください。相手はそれをコピーし、「招待を貼り付け」を選ぶと参加できます。",
			"A를 누르면 내 게임 초대를 복사합니다.\n\n상대에게 보내십시오. 상대가 복사한 뒤 초대 붙여넣기를 선택하면 참가합니다.",
			"按 A 複製您遊戲的邀請。\n\n將它傳給別人：對方複製後選擇「貼上邀請」即可加入。")
		.Add("REFII_MP_INVITE_COPIED",
			"Invitation copied to your clipboard.",
			"Invitation copiée dans votre presse-papiers.",
			"Einladung in deine Zwischenablage kopiert.",
			"Invito copiato negli appunti.",
			"Invitación copiada en tu portapapeles.",
			"Приглашение скопировано в буфер обмена.",
			"Zaproszenie skopiowano do schowka.",
			"Pozvánka zkopírována do schránky.",
			"A meghívó a vágólapra másolva.",
			"招待をクリップボードにコピーしました。",
			"초대를 클립보드에 복사했습니다.",
			"邀請已複製到剪貼簿。")
		.Add("REFII_MP_PASTE_INVITE",
			"Paste invite",
			"Coller l'invitation",
			"Einladung einfügen",
			"Incolla invito",
			"Pegar invitación",
			"Вставить приглашение",
			"Wklej zaproszenie",
			"Vložit pozvánku",
			"Meghívó beillesztése",
			"招待を貼り付け",
			"초대 붙여넣기",
			"貼上邀請")
		.Add("REFII_MP_ABOUT_PASTE_INVITE",
			"Copy an invitation someone sent you, then choose this.\n\nA joins their game.",
			"Copiez une invitation qu'on vous a envoyée, puis choisissez cette ligne.\n\nA rejoint la partie.",
			"Kopiere eine Einladung, die dir jemand geschickt hat, und wähle dann diese Zeile.\n\nA tritt dem Spiel bei.",
			"Copia un invito che ti è stato mandato, poi scegli questa riga.\n\nA si unisce alla partita.",
			"Copia una invitación que te hayan enviado y luego elige esta fila.\n\nA se une a la partida.",
			"Скопируйте присланное вам приглашение, затем выберите эту строку.\n\nA — присоединиться к игре.",
			"Skopiuj zaproszenie, które ktoś ci wysłał, a potem wybierz ten wiersz.\n\nA dołącza do gry.",
			"Zkopíruj pozvánku, kterou ti někdo poslal, a pak zvol tento řádek.\n\nA se připojí ke hře.",
			"Másold ki a kapott meghívót, majd válaszd ezt a sort.\n\nAz A csatlakozik a játékhoz.",
			"送られてきた招待をコピーしてから、これを選んでください。\n\nA でそのゲームに参加します。",
			"받은 초대를 복사한 다음 이 항목을 선택하십시오.\n\nA로 상대의 게임에 참가합니다.",
			"請先複製別人傳給您的邀請，再選擇此項目。\n\n按 A 加入對方的遊戲。")
		.Add("REFII_MP_INVITE_CODE_BAD",
			"Your clipboard holds no invitation to this game.\n\nCopy the whole REXI- code and try again.",
			"Votre presse-papiers ne contient aucune invitation pour ce jeu.\n\nCopiez tout le code REXI- et réessayez.",
			"Deine Zwischenablage enthält keine Einladung zu diesem Spiel.\n\nKopiere den ganzen REXI-Code und versuche es erneut.",
			"Negli appunti non c'è alcun invito per questo gioco.\n\nCopia tutto il codice REXI- e riprova.",
			"Tu portapapeles no contiene ninguna invitación a este juego.\n\nCopia el código REXI- completo e inténtalo de nuevo.",
			"В буфере обмена нет приглашения в эту игру.\n\nСкопируйте код REXI- целиком и попробуйте снова.",
			"W schowku nie ma zaproszenia do tej gry.\n\nSkopiuj cały kod REXI- i spróbuj ponownie.",
			"Ve schránce není žádná pozvánka do této hry.\n\nZkopíruj celý kód REXI- a zkus to znovu.",
			"A vágólapon nincs meghívó ehhez a játékhoz.\n\nMásold ki a teljes REXI- kódot, és próbáld újra.",
			"クリップボードにこのゲームへの招待がありません。\n\nREXI- コード全体をコピーして、もう一度お試しください。",
			"클립보드에 이 게임의 초대가 없습니다.\n\nREXI- 코드 전체를 복사한 뒤 다시 시도하십시오.",
			"剪貼簿中沒有此遊戲的邀請。\n\n請複製完整的 REXI- 代碼後再試一次。")
		.Add("REFII_MP_NO_FRIENDS", "No Friends", "Aucun ami", "Keine Freunde", "Nessun amico", "Sin amigos",
			"Нет друзей", "Brak znajomych", "Žádní přátelé", "Nincsenek barátok", "フレンドはいません", "친구 없음",
			"沒有好友")
		.Add("REFII_MP_NO_REQUESTS", "No Requests", "Aucune demande", "Keine Anfragen", "Nessuna richiesta",
			"Sin solicitudes", "Нет запросов", "Brak próśb", "Žádné žádosti", "Nincsenek kérelmek",
			"リクエストはありません", "요청 없음", "沒有請求")
		.Add("REFII_MP_NO_INVITATIONS", "No Invitations", "Aucune invitation", "Keine Einladungen", "Nessun invito",
			"Sin invitaciones", "Нет приглашений", "Brak zaproszeń", "Žádné pozvánky", "Nincsenek meghívások",
			"招待はありません", "초대 없음", "沒有邀請")
		.Add("REFII_MP_NO_GAMES", "No Games", "Aucune partie", "Keine Spiele", "Nessuna partita", "Sin partidas",
			"Нет игр", "Brak gier", "Žádné hry", "Nincsenek játékok", "ゲームはありません", "게임 없음", "沒有遊戲")
		.Add("REFII_MP_MODS_NO_FOLDER", "No mods folder found", "Dossier de mods introuvable",
			"Kein Mod-Ordner gefunden", "Cartella delle mod non trovata", "No se ha encontrado la carpeta de mods",
			"Папка модов не найдена", "Nie znaleziono folderu modów", "Složka módů nenalezena",
			"Nem található modmappa", "MOD フォルダーが見つかりません", "모드 폴더를 찾을 수 없습니다",
			"找不到模組資料夾")
		.Add("REFII_MP_MODS_UNREADABLE", "The mod load order could not be read",
			"L'ordre de chargement des mods n'a pas pu être lu", "Die Mod-Ladereihenfolge konnte nicht gelesen werden",
			"Impossibile leggere l'ordine di caricamento delle mod",
			"No se ha podido leer el orden de carga de los mods", "Не удалось прочитать порядок загрузки модов",
			"Nie udało się odczytać kolejności wczytywania modów", "Pořadí načítání módů se nepodařilo přečíst",
			"A modok betöltési sorrendjét nem sikerült beolvasni", "MOD の読み込み順を読み取れませんでした",
			"모드 불러오기 순서를 읽을 수 없습니다", "無法讀取模組載入順序")
		.Add("REFII_MP_NO_MODS", "No Mods", "Aucun mod", "Keine Mods", "Nessuna mod", "Sin mods", "Нет модов",
			"Brak modów", "Žádné módy", "Nincsenek modok", "MOD はありません", "모드 없음", "沒有模組")
		.Add("REFII_MP_STATE_IN_A_GAME", "in a game", "en jeu", "im Spiel", "in partita", "en una partida", "в игре",
			"w grze", "ve hře", "játékban", "ゲーム中", "게임 중", "遊戲中")
		.Add("REFII_MP_STATE_IN_TITLE", "in {0}", "joue à {0}", "spielt {0}", "gioca a {0}", "juega a {0}",
			"в игре {0}", "w grze {0}", "ve hře {0}", "játékban: {0}", "{0} をプレイ中", "{0} 플레이 중", "正在玩 {0}")
		.Add("REFII_MP_STATE_ONLINE", "online", "en ligne", "online", "online", "en línea", "в сети", "online",
			"online", "online", "オンライン", "온라인", "線上")
		.Add("REFII_MP_STATE_OFFLINE", "offline", "hors ligne", "offline", "offline", "sin conexión", "не в сети",
			"offline", "offline", "offline", "オフライン", "오프라인", "離線")
		.Add("REFII_MP_REQUEST_REACHED",
			"Your friend request reached {0}.\n\nThey appear under Friends once they accept.",
			"Votre demande d'ami est parvenue à {0}.\n\nCe joueur apparaîtra dans Amis dès qu'il aura accepté.",
			"Deine Freundschaftsanfrage hat {0} erreicht.\n\nNach der Annahme erscheint der Spieler unter Freunde.",
			"La tua richiesta di amicizia è arrivata a {0}.\n\nIl giocatore comparirà in Amici quando avrà accettato.",
			"Tu solicitud de amistad ha llegado a {0}.\n\nAparecerá en Amigos cuando la acepte.",
			"Ваш запрос в друзья доставлен игроку {0}.\n\nИгрок появится в разделе «Друзья», когда примет его.",
			"Twoja prośba o dodanie do znajomych dotarła do gracza {0}.\n\nGracz pojawi się w Znajomych, gdy ją przyjmie.",
			"Tvoje žádost o přátelství dorazila k hráči {0}.\n\nMezi Přáteli se objeví, až ji přijme.",
			"A barátkérelmed megérkezett: {0}.\n\nA Barátok között jelenik meg, amint elfogadja.",
			"フレンドリクエストが {0} に届きました。\n\n相手が承認するとフレンドに表示されます。",
			"친구 요청이 {0} 님에게 전달되었습니다.\n\n상대가 수락하면 친구 목록에 표시됩니다.",
			"您的好友請求已送達 {0}。\n\n對方接受後就會出現在好友中。")
		.Add("REFII_MP_INVITE_UNDELIVERED",
			"Your invitation to {0} could not be delivered.\n\nThey may be offline; invite them again.",
			"Votre invitation à {0} n'a pas pu être remise.\n\nCe joueur est peut-être hors ligne ; invitez-le de nouveau.",
			"Deine Einladung an {0} konnte nicht zugestellt werden.\n\nDer Spieler ist vielleicht offline; lade ihn erneut ein.",
			"Impossibile recapitare il tuo invito a {0}.\n\nIl giocatore potrebbe essere offline; invitalo di nuovo.",
			"No se ha podido entregar tu invitación a {0}.\n\nPuede que esté sin conexión; invítale de nuevo.",
			"Ваше приглашение игроку {0} не удалось доставить.\n\nВозможно, игрок не в сети; пригласите его ещё раз.",
			"Nie udało się dostarczyć twojego zaproszenia do gracza {0}.\n\nGracz może być offline; zaproś go ponownie.",
			"Tvoji pozvánku hráči {0} se nepodařilo doručit.\n\nMožná je offline; pozvi ho znovu.",
			"A meghívódat nem sikerült kézbesíteni: {0}.\n\nLehet, hogy offline; hívd meg újra.",
			"{0} への招待を届けられませんでした。\n\n相手がオフラインの可能性があります。もう一度招待してください。",
			"{0} 님에게 초대를 전달할 수 없습니다.\n\n상대가 오프라인일 수 있습니다. 다시 초대하십시오.",
			"無法將邀請送達 {0}。\n\n對方可能已離線；請再邀請一次。")
		.Add("REFII_MP_JOIN_UNANSWERED", "{0} did not answer the join.\n\nTry again once they are in a game.",
			"{0} n'a pas répondu à la demande de connexion.\n\nRéessayez quand ce joueur sera en jeu.",
			"{0} hat auf den Beitritt nicht geantwortet.\n\nVersuche es erneut, sobald der Spieler im Spiel ist.",
			"{0} non ha risposto alla richiesta di accesso.\n\nRiprova quando il giocatore sarà in partita.",
			"{0} no ha respondido a la solicitud de unión.\n\nInténtalo de nuevo cuando esté en una partida.",
			"{0} не отвечает на запрос о присоединении.\n\nПовторите попытку, когда игрок будет в игре.",
			"{0} nie odpowiada na prośbę o dołączenie.\n\nSpróbuj ponownie, gdy gracz będzie w grze.",
			"{0} neodpovídá na žádost o připojení.\n\nZkus to znovu, až bude ve hře.",
			"{0} nem válaszolt a csatlakozásra.\n\nPróbáld újra, amikor játékban van.",
			"{0} から参加への応答がありませんでした。\n\n相手がゲーム中のときにもう一度お試しください。",
			"{0} 님이 참가 요청에 응답하지 않았습니다.\n\n상대가 게임 중일 때 다시 시도하십시오.",
			"{0} 沒有回應加入請求。\n\n請在對方進入遊戲後再試一次。")
		.Add("REFII_MP_NET_ERROR", "RexNet reported an error.", "RexNet a signalé une erreur.",
			"RexNet hat einen Fehler gemeldet.", "RexNet ha segnalato un errore.", "RexNet ha notificado un error.",
			"RexNet сообщил об ошибке.", "RexNet zgłosił błąd.", "RexNet ohlásil chybu.", "A RexNet hibát jelzett.",
			"RexNet がエラーを報告しました。", "RexNet에서 오류를 보고했습니다.", "RexNet 回報了錯誤。")
		.Add("REFII_MP_REQUEST_DECLINED", "{0} declined your friend request.\n\nYou can ask again.",
			"{0} a refusé votre demande d'ami.\n\nVous pouvez la renvoyer.",
			"{0} hat deine Freundschaftsanfrage abgelehnt.\n\nDu kannst erneut anfragen.",
			"{0} ha rifiutato la tua richiesta di amicizia.\n\nPuoi inviarla di nuovo.",
			"{0} ha rechazado tu solicitud de amistad.\n\nPuedes volver a enviarla.",
			"{0} отклоняет ваш запрос в друзья.\n\nВы можете отправить его снова.",
			"{0} odrzuca twoją prośbę o dodanie do znajomych.\n\nMożesz wysłać ją ponownie.",
			"{0} odmítá tvoji žádost o přátelství.\n\nMůžeš ji poslat znovu.",
			"{0} elutasította a barátkérelmedet.\n\nÚjra megkérdezheted.",
			"{0} がフレンドリクエストを拒否しました。\n\nもう一度送信できます。",
			"{0} 님이 친구 요청을 거절했습니다.\n\n다시 요청할 수 있습니다.",
			"{0} 拒絕了您的好友請求。\n\n您可以再次提出請求。")
		.Add("REFII_MP_ASKS_TO_JOIN", "{0} asks to join your game", "{0} demande à rejoindre votre partie",
			"{0} möchte deinem Spiel beitreten", "{0} chiede di unirsi alla tua partita",
			"{0} pide unirse a tu partida", "{0} просит принять в вашу игру", "{0} prosi o dołączenie do twojej gry",
			"{0} žádá o připojení k tvé hře", "{0} csatlakozna a játékodhoz", "{0} がゲームへの参加を希望しています",
			"{0} 님이 게임 참가를 요청했습니다", "{0} 想加入您的遊戲")
		.Add("REFII_MP_DECLINE", "    Decline", "    Refuser", "    Ablehnen", "    Rifiuta", "    Rechazar",
			"    Отклонить", "    Odrzuć", "    Odmítnout", "    Elutasítás", "    拒否", "    거절", "    拒絕")
		.Add("REFII_MP_SELF_NAMED", "\"{0}\" (self-named)", "\"{0}\" (nom déclaré par le joueur)",
			"\"{0}\" (selbst gewählter Name)", "\"{0}\" (nome dichiarato dal giocatore)",
			"\"{0}\" (nombre indicado por el jugador)", "\"{0}\" (имя указано самим игроком)",
			"\"{0}\" (nazwa podana przez gracza)", "\"{0}\" (jméno uvedené hráčem)",
			"\"{0}\" (a játékos által megadott név)", "\"{0}\" (本人が名乗った名前)", "\"{0}\" (본인이 밝힌 이름)",
			"\"{0}\" (對方自稱的名稱)")
		.Add("REFII_MP_DISMISS", "    Dismiss", "    Ignorer", "    Verwerfen", "    Ignora", "    Descartar",
			"    Скрыть", "    Pomiń", "    Zahodit", "    Elvetés", "    無視", "    무시", "    忽略")
		.Add("REFII_MP_INVITED_YOU", "{0} invited you", "{0} vous invite", "{0} lädt dich ein", "{0} ti invita",
			"{0} te invita", "{0} приглашает вас", "{0} zaprasza cię", "{0} tě zve", "{0} meghívott",
			"{0} から招待されました", "{0} 님이 초대했습니다", "{0} 邀請了您")
		.Add("REFII_MP_GAME_OF", "{0}'s game", "Partie de {0}", "Spiel von {0}", "Partita di {0}", "Partida de {0}",
			"Игра {0}", "Gra gracza {0}", "Hra hráče {0}", "{0} játéka", "{0} のゲーム", "{0} 님의 게임", "{0} 的遊戲")
		.Add("REFII_MP_GAME_OPEN", "{0} — {1}/{2} open", "{0} — {1}/{2} places libres", "{0} — {1}/{2} frei",
			"{0} — {1}/{2} posti liberi", "{0} — {1}/{2} libres", "{0} — свободно {1}/{2}", "{0} — wolne {1}/{2}",
			"{0} — volno {1}/{2}", "{0} — {1}/{2} szabad", "{0} — 空き {1}/{2}", "{0} — 빈자리 {1}/{2}",
			"{0} — {1}/{2} 空位")
		.Add("REFII_MP_HOSTING_OFF", "Hosting is unavailable — RexNet is off",
			"Hébergement indisponible — RexNet est désactivé", "Spielleitung nicht verfügbar — RexNet ist aus",
			"Hosting non disponibile — RexNet è disattivato", "Alojamiento no disponible — RexNet está desactivado",
			"Вести игру нельзя — RexNet выключен", "Prowadzenie gry niedostępne — RexNet jest wyłączony",
			"Hostování není dostupné — RexNet je vypnutý", "A játékvezetés nem érhető el — a RexNet ki van kapcsolva",
			"ホストできません — RexNet がオフです", "호스트할 수 없습니다 — RexNet이 꺼져 있습니다",
			"無法主持遊戲 — RexNet 已關閉")
		.Add("REFII_MP_JOIN_ANYONE", "Who can join: Anyone", "Qui peut rejoindre : tout le monde",
			"Wer beitreten darf: Alle", "Chi può unirsi: chiunque", "Quién puede unirse: cualquiera",
			"Кто может присоединиться: все", "Kto może dołączyć: każdy", "Kdo se může připojit: kdokoli",
			"Ki csatlakozhat: bárki", "参加できる相手: 誰でも", "참가 가능: 누구나", "誰可以加入：任何人")
		.Add("REFII_MP_JOIN_INVITES", "Who can join: Invites only", "Qui peut rejoindre : sur invitation",
			"Wer beitreten darf: Nur mit Einladung", "Chi può unirsi: solo su invito",
			"Quién puede unirse: solo con invitación", "Кто может присоединиться: только по приглашению",
			"Kto może dołączyć: tylko zaproszeni", "Kdo se může připojit: jen pozvaní",
			"Ki csatlakozhat: csak meghívással", "参加できる相手: 招待のみ", "참가 가능: 초대만",
			"誰可以加入：僅限邀請")
		.Add("REFII_MP_JOIN_NO_ONE", "Who can join: No one", "Qui peut rejoindre : personne",
			"Wer beitreten darf: Niemand", "Chi può unirsi: nessuno", "Quién puede unirse: nadie",
			"Кто может присоединиться: никто", "Kto może dołączyć: nikt", "Kdo se může připojit: nikdo",
			"Ki csatlakozhat: senki", "参加できる相手: 誰も不可", "참가 가능: 없음", "誰可以加入：無人")
		.Add("REFII_MP_NOT_HOSTED", " — no game is hosted yet", " — aucune partie hébergée pour l'instant",
			" — noch wird kein Spiel geleitet", " — nessuna partita ospitata per ora",
			" — aún no se aloja ninguna partida", " — игра ещё не ведётся", " — żadna gra nie jest jeszcze prowadzona",
			" — zatím se nehostuje žádná hra", " — még nincs vezetett játék", " — まだゲームをホストしていません",
			" — 아직 호스트 중인 게임이 없습니다", " — 尚未主持遊戲")
		.Add("REFII_MP_MY_STATUS", "My status: {0}", "Mon statut : {0}", "Mein Status: {0}", "Il mio stato: {0}",
			"Mi estado: {0}", "Мой статус: {0}", "Mój status: {0}", "Můj stav: {0}", "Állapotom: {0}",
			"自分のステータス: {0}", "내 상태: {0}", "我的狀態：{0}")
		.Add("REFII_MP_SEND", "Send: {0}", "Envoyer : {0}", "Senden: {0}", "Invia: {0}", "Enviar: {0}",
			"Отправить: {0}", "Wyślij: {0}", "Poslat: {0}", "Küldés: {0}", "送信: {0}", "보내기: {0}", "傳送：{0}")
		.Add("REFII_MP_ABOUT_FRIENDS", "Everyone who has added you, and what they are doing.",
			"Tous ceux qui vous ont ajouté, et ce qu'ils font.",
			"Alle, die dich hinzugefügt haben, und was sie gerade tun.",
			"Tutti quelli che ti hanno aggiunto e cosa stanno facendo.",
			"Todos los que te han añadido y lo que están haciendo.", "Все, кто добавил вас, и чем они заняты.",
			"Wszyscy, którzy cię dodali, i to, co robią.", "Všichni, kdo si tě přidali, a co právě dělají.",
			"Mindenki, aki felvett téged, és hogy épp mit csinál.", "あなたを追加した全員と、その現在の状況です。",
			"나를 추가한 모든 사람과 그들이 하고 있는 일입니다.", "所有已新增您的人，以及他們正在做什麼。")
		.Add("REFII_MP_ABOUT_REQUESTS", "People asking to be your friend or to join your game. A accepts.",
			"Les joueurs qui demandent à devenir votre ami ou à rejoindre votre partie. A accepte.",
			"Spieler, die dein Freund werden oder deinem Spiel beitreten möchten. A nimmt an.",
			"Giocatori che chiedono la tua amicizia o di unirsi alla tua partita. A accetta.",
			"Jugadores que piden ser tus amigos o unirse a tu partida. A acepta.",
			"Игроки, которые просятся к вам в друзья или в вашу игру. A — принять.",
			"Gracze, którzy proszą o dodanie do znajomych lub o dołączenie do twojej gry. A przyjmuje.",
			"Hráči, kteří žádají o přátelství nebo o připojení k tvé hře. A přijímá.",
			"Játékosok, akik a barátaid lennének vagy csatlakoznának a játékodhoz. Az A elfogadja.",
			"フレンドになりたい、またはゲームに参加したいプレイヤーです。A で承認します。",
			"친구가 되거나 게임에 참가하려는 플레이어입니다. A로 수락합니다.",
			"想成為您的好友或加入您遊戲的玩家。按 A 接受。")
		.Add("REFII_MP_ABOUT_INVITES", "Games you have been invited to. A joins.",
			"Les parties auxquelles vous êtes invité. A rejoint la partie.",
			"Spiele, zu denen du eingeladen wurdest. A tritt bei.",
			"Partite a cui sei stato invitato. A ti fa entrare.", "Partidas a las que te han invitado. A te une.",
			"Игры, в которые вас пригласили. A — присоединиться.", "Gry, do których cię zaproszono. A dołącza.",
			"Hry, do kterých tě někdo pozval. A se připojí.", "Játékok, amelyekbe meghívtak. Az A csatlakozik.",
			"招待されたゲームです。A で参加します。", "초대받은 게임입니다. A로 참가합니다.",
			"您受邀加入的遊戲。按 A 加入。")
		.Add("REFII_MP_ABOUT_GAMES",
			"Everyone online who is in a game you can ask to join, friends first.",
			"Tous les joueurs en ligne dont vous pouvez demander à rejoindre la partie, vos amis en premier.",
			"Alle Spieler online, deren Spiel du beitreten kannst, wenn sie zustimmen, Freunde zuerst.",
			"Tutti i giocatori online a cui puoi chiedere di unirti, prima gli amici.",
			"Todos los jugadores en línea a cuya partida puedes pedir unirte, primero los amigos.",
			"Все игроки в сети, к которым можно попроситься в игру; сначала друзья.",
			"Wszyscy gracze online, do których gry możesz poprosić o dołączenie, najpierw znajomi.",
			"Všichni hráči online, k jejichž hře můžeš požádat o připojení, nejdřív přátelé.",
			"Minden online játékos, akinek a játékához csatlakozást kérhetsz, elöl a barátokkal.",
			"参加をリクエストできるゲーム中のプレイヤーです。フレンドが先に表示されます。",
			"참가를 요청할 수 있는 게임 중인 온라인 플레이어입니다. 친구가 먼저 표시됩니다.",
			"所有您可以請求加入其遊戲的線上玩家，好友優先。")
		.Add("REFII_MP_FRIEND_HOSTING_GAME", "In a game, and hosting.\n\nA asks them for an invitation.",
			"En jeu, et héberge la partie.\n\nA lui demande une invitation.",
			"Im Spiel und leitet es.\n\nA bittet um eine Einladung.",
			"In partita, e la ospita.\n\nA gli chiede un invito.",
			"En una partida, y la aloja.\n\nA le pide una invitación.",
			"В игре и ведёт её.\n\nA — попросить приглашение.", "W grze i ją prowadzi.\n\nA prosi o zaproszenie.",
			"Ve hře a hostuje ji.\n\nA požádá o pozvánku.", "Játékban van, és ő vezeti.\n\nAz A meghívót kér tőle.",
			"ゲーム中で、ホストしています。\n\nA で招待を依頼します。",
			"게임 중이며 호스트하고 있습니다.\n\nA로 초대를 요청합니다.",
			"正在遊戲中並主持遊戲。\n\n按 A 向對方請求邀請。")
		.Add("REFII_MP_FRIEND_HOSTING_TITLE", "In {0}, and hosting.\n\nA asks them for an invitation.",
			"Joue à {0}, et héberge la partie.\n\nA lui demande une invitation.",
			"Spielt {0} und leitet das Spiel.\n\nA bittet um eine Einladung.",
			"Gioca a {0}, e ospita la partita.\n\nA gli chiede un invito.",
			"Juega a {0}, y aloja la partida.\n\nA le pide una invitación.",
			"В игре {0} и ведёт её.\n\nA — попросить приглашение.",
			"W grze {0} i ją prowadzi.\n\nA prosi o zaproszenie.", "Ve hře {0} a hostuje ji.\n\nA požádá o pozvánku.",
			"Játékban: {0}, és ő vezeti.\n\nAz A meghívót kér tőle.",
			"{0} をプレイ中で、ホストしています。\n\nA で招待を依頼します。",
			"{0} 플레이 중이며 호스트하고 있습니다.\n\nA로 초대를 요청합니다.",
			"正在玩 {0} 並主持遊戲。\n\n按 A 向對方請求邀請。")
		.Add("REFII_MP_FRIEND_ONLINE", "Online, not in a game.\n\nYou can ask to join once they are playing.",
			"En ligne, pas en jeu.\n\nVous pourrez demander à le rejoindre une fois qu'il jouera.",
			"Online, nicht im Spiel.\n\nSobald er spielt, kannst du fragen, ob du beitreten darfst.",
			"Online, non in partita.\n\nPotrai chiedere di unirti quando starà giocando.",
			"En línea, fuera de partida.\n\nPodrás pedir unirte cuando esté jugando.",
			"В сети, не в игре.\n\nКогда он начнёт играть, можно будет попроситься к нему.",
			"Online, poza grą.\n\nGdy zacznie grać, możesz poprosić o dołączenie.",
			"Online, není ve hře.\n\nAž bude hrát, můžeš požádat o připojení.",
			"Online, nincs játékban.\n\nHa játszik, kérheted, hogy csatlakozhass.",
			"オンラインですが、ゲーム中ではありません。\n\nプレイを始めたら参加をリクエストできます。", "온라인이지만 게임 중이 아닙니다.\n\n상대가 플레이를 시작하면 참가를 요청할 수 있습니다.",
			"在線上，但不在遊戲中。\n\n對方開始遊戲後，您即可請求加入。")
		.Add("REFII_MP_FRIEND_OFFLINE", "Offline.\n\nThey appear here again when they next play.",
			"Hors ligne.\n\nCe joueur réapparaîtra ici la prochaine fois qu'il jouera.",
			"Offline.\n\nDer Spieler erscheint hier wieder, sobald er das nächste Mal spielt.",
			"Offline.\n\nIl giocatore ricomparirà qui quando giocherà di nuovo.",
			"Sin conexión.\n\nVolverá a aparecer aquí la próxima vez que juegue.",
			"Не в сети.\n\nИгрок снова появится здесь, когда начнёт играть.",
			"Offline.\n\nGracz pojawi się tu znowu, gdy następnym razem zagra.",
			"Offline.\n\nZnovu se tu objeví, až bude příště hrát.",
			"Offline.\n\nÚjra megjelenik itt, amikor legközelebb játszik.",
			"オフラインです。\n\n次にプレイしたときに、またここに表示されます。",
			"오프라인입니다.\n\n다음에 플레이하면 여기에 다시 표시됩니다.",
			"離線。\n\n對方下次遊玩時會再次出現在這裡。")
		.Add("REFII_MP_PUBLIC_FULL", "A public game, full ({0} of {1} taken).",
			"Une partie publique, complète ({0} places sur {1} occupées).",
			"Ein öffentliches Spiel, voll ({0} von {1} belegt).",
			"Una partita pubblica, al completo ({0} posti su {1} occupati).",
			"Una partida pública, completa ({0} de {1} plazas ocupadas).",
			"Открытая игра, мест нет (занято {0} из {1}).", "Gra publiczna, pełna (zajęte {0} z {1}).",
			"Veřejná hra, plná (obsazeno {0} z {1}).", "Nyilvános játék, megtelt ({0} / {1} foglalt).",
			"公開ゲーム、満員です ({1} 枠中 {0} 枠使用中)。", "공개 게임, 만원입니다 ({1}자리 중 {0}자리 사용 중).",
			"公開遊戲，已滿 (已佔用 {0}/{1})。")
		.Add("REFII_MP_PUBLIC_OPEN", "A public game, {0} of {1} open.",
			"Une partie publique, {0} places libres sur {1}.", "Ein öffentliches Spiel, {0} von {1} frei.",
			"Una partita pubblica, {0} posti liberi su {1}.", "Una partida pública, {0} de {1} plazas libres.",
			"Открытая игра, свободно {0} из {1}.", "Gra publiczna, wolne {0} z {1}.", "Veřejná hra, volno {0} z {1}.",
			"Nyilvános játék, {0} / {1} szabad.", "公開ゲーム、{1} 枠中 {0} 枠が空いています。",
			"공개 게임, {1}자리 중 {0}자리가 비어 있습니다.", "公開遊戲，{0}/{1} 空位。")
		.Add("REFII_MP_NEEDS_INVITE", "It needs an invitation.", "Elle nécessite une invitation.",
			"Es erfordert eine Einladung.", "Richiede un invito.", "Requiere invitación.", "Нужно приглашение.",
			"Wymaga zaproszenia.", "Vyžaduje pozvánku.", "Meghívó kell hozzá.", "招待が必要です。",
			"초대가 필요합니다.", "需要邀請。")
		.Add("REFII_MP_A_JOINS", "A asks the host to let you in.", "A demande à l'hôte de vous laisser entrer.",
			"A bittet den Host, dich hereinzulassen.", "A chiede all'host di farti entrare.",
			"A pide al anfitrión que te deje entrar.", "A — попросить хоста впустить вас.",
			"A prosi gospodarza o wpuszczenie.", "A požádá hostitele, aby tě pustil.",
			"Az A megkéri a házigazdát, hogy engedjen be.", "A でホストに参加をリクエストします。",
			"A로 호스트에게 참가를 요청합니다.", "按 A 請主持人讓您加入。")
		.Add("REFII_MP_NOT_LISTED", "This player is no longer listed.", "Ce joueur n'est plus dans la liste.",
			"Dieser Spieler ist nicht mehr aufgeführt.", "Questo giocatore non è più in elenco.",
			"Este jugador ya no aparece en la lista.", "Этого игрока больше нет в списке.",
			"Tego gracza nie ma już na liście.", "Tento hráč už v seznamu není.", "Ez a játékos már nincs a listán.",
			"このプレイヤーはもう一覧にありません。", "이 플레이어는 더 이상 목록에 없습니다.", "此玩家已不在清單中。")
		.Add("REFII_MP_REQUEST_WANTS", "Wants to be your friend.", "Souhaite devenir votre ami.",
			"Möchte dein Freund werden.", "Vuole diventare tuo amico.", "Quiere ser tu amigo.",
			"Просится к вам в друзья.", "Chce zostać twoim znajomym.", "Chce být tvým přítelem.",
			"A barátod szeretne lenni.", "フレンドになりたがっています。", "친구가 되고 싶어 합니다.",
			"想成為您的好友。")
		.Add("REFII_MP_REQUEST_ANSWER", "A accepts; the row below dismisses.",
			"A accepte ; la ligne du dessous ignore la demande.",
			"A nimmt an; die Zeile darunter verwirft die Anfrage.", "A accetta; la riga sotto ignora la richiesta.",
			"A acepta; la fila de abajo descarta la solicitud.", "A — принять; строка ниже скрывает запрос.",
			"A przyjmuje; wiersz poniżej pomija prośbę.", "A přijímá; řádek níže žádost zahodí.",
			"Az A elfogadja; az alatta lévő sor elveti.", "A で承認、下の行で無視します。",
			"A로 수락하고, 아래 줄로 무시합니다.", "按 A 接受；下一列可忽略此請求。")
		.Add("REFII_MP_REQUEST_WITHDRAWN", "This request has been withdrawn.", "Cette demande a été retirée.",
			"Diese Anfrage wurde zurückgezogen.", "Questa richiesta è stata ritirata.",
			"Esta solicitud se ha retirado.", "Этот запрос отозван.", "Ta prośba została wycofana.",
			"Tato žádost byla stažena.", "Ezt a kérelmet visszavonták.", "このリクエストは取り下げられました。",
			"이 요청은 취소되었습니다.", "此請求已被撤回。")
		.Add("REFII_MP_ABOUT_DISMISS",
			"Drops this request without answering it.\n\nThey are not told, and they can ask again.",
			"Écarte cette demande sans y répondre.\n\nLe joueur n'en est pas informé et peut la renvoyer.",
			"Verwirft diese Anfrage, ohne sie zu beantworten.\n\nDer Spieler erfährt nichts davon und kann erneut anfragen.",
			"Scarta questa richiesta senza rispondere.\n\nIl giocatore non viene avvisato e può inviarla di nuovo.",
			"Descarta esta solicitud sin responderla.\n\nEl jugador no recibe aviso y puede volver a enviarla.",
			"Скрывает этот запрос без ответа.\n\nИгроку ничего не сообщается, и он может отправить запрос снова.",
			"Pomija tę prośbę bez odpowiedzi.\n\nGracz nie dostaje powiadomienia i może poprosić ponownie.",
			"Zahodí tuto žádost bez odpovědi.\n\nHráč se to nedozví a může požádat znovu.",
			"Válasz nélkül elveti ezt a kérelmet.\n\nA játékos nem kap értesítést, és újra kérheti.",
			"このリクエストに応答せずに破棄します。\n\n相手には通知されず、相手はもう一度リクエストできます。",
			"이 요청에 응답하지 않고 버립니다.\n\n상대에게 알리지 않으며, 상대는 다시 요청할 수 있습니다.",
			"不回應並捨棄此請求。\n\n對方不會收到通知，並可再次提出請求。")
		.Add("REFII_MP_ABOUT_JOINASK",
			"Asked through Discord to join your game.\n\nA sends them the invite; the row below declines. Unanswered, the ask lapses on its own.",
			"A demandé via Discord à rejoindre votre partie.\n\nA lui envoie l'invitation ; la ligne du dessous refuse. Sans réponse, la demande expire d'elle-même.",
			"Hat über Discord angefragt, deinem Spiel beizutreten.\n\nA sendet die Einladung; die Zeile darunter lehnt ab. Ohne Antwort läuft die Anfrage von selbst ab.",
			"Ha chiesto tramite Discord di unirsi alla tua partita.\n\nA gli invia l'invito; la riga sotto rifiuta. Senza risposta, la richiesta scade da sola.",
			"Ha pedido por Discord unirse a tu partida.\n\nA le envía la invitación; la fila de abajo la rechaza. Sin respuesta, la solicitud caduca sola.",
			"Запрос через Discord на присоединение к вашей игре.\n\nA — отправить приглашение; строка ниже отклоняет запрос. Без ответа запрос истечёт сам.",
			"Prośba przez Discord o dołączenie do twojej gry.\n\nA wysyła zaproszenie; wiersz poniżej odrzuca. Bez odpowiedzi prośba sama wygaśnie.",
			"Žádost přes Discord o připojení k tvé hře.\n\nA pošle pozvánku; řádek níže odmítne. Bez odpovědi žádost sama vyprší.",
			"A Discordon kérte, hogy csatlakozhasson a játékodhoz.\n\nAz A elküldi neki a meghívót; az alatta lévő sor elutasítja. Válasz nélkül a kérés magától lejár.",
			"Discord 経由であなたのゲームへの参加を希望しています。\n\nA で招待を送信、下の行で拒否します。応答しない場合、リクエストは自動的に期限切れになります。",
			"Discord를 통해 게임 참가를 요청했습니다.\n\nA로 초대를 보내고, 아래 줄로 거절합니다. 응답하지 않으면 요청은 저절로 만료됩니다.",
			"透過 Discord 請求加入您的遊戲。\n\n按 A 送出邀請；下一列可拒絕。若未回應，請求會自行失效。")
		.Add("REFII_MP_ABOUT_JOINDENY", "Tells Discord no.\n\nThey can ask again.",
			"Répond non à Discord.\n\nLe joueur peut redemander.",
			"Antwortet Discord mit Nein.\n\nDer Spieler kann erneut anfragen.",
			"Risponde di no a Discord.\n\nIl giocatore può chiedere di nuovo.",
			"Responde que no a Discord.\n\nEl jugador puede volver a pedirlo.",
			"Отвечает Discord отказом.\n\nИгрок может попросить снова.",
			"Odpowiada Discordowi odmownie.\n\nGracz może poprosić ponownie.",
			"Odpoví Discordu, že ne.\n\nHráč může požádat znovu.",
			"Nemet mond a Discordnak.\n\nA játékos újra kérheti.",
			"Discord に拒否を伝えます。\n\n相手はもう一度リクエストできます。",
			"Discord에 거절을 알립니다.\n\n상대는 다시 요청할 수 있습니다.",
			"向 Discord 回覆拒絕。\n\n對方可再次提出請求。")
		.Add("REFII_MP_ABOUT_INVITE", "You have been invited to this game.\n\nA joins it.",
			"Vous êtes invité à cette partie.\n\nA la rejoint.",
			"Du wurdest zu diesem Spiel eingeladen.\n\nA tritt bei.",
			"Sei stato invitato a questa partita.\n\nA ti fa entrare.", "Te han invitado a esta partida.\n\nA te une.",
			"Вас пригласили в эту игру.\n\nA — присоединиться.", "Zaproszono cię do tej gry.\n\nA dołącza.",
			"Někdo tě pozval do této hry.\n\nA se připojí.", "Meghívtak ebbe a játékba.\n\nAz A csatlakozik.",
			"このゲームに招待されています。\n\nA で参加します。", "이 게임에 초대받았습니다.\n\nA로 참가합니다.",
			"您已受邀加入此遊戲。\n\n按 A 加入。")
		.Add("REFII_MP_MOD_MISSING", "This mod is enabled but its package is missing from the mods folder.",
			"Ce mod est activé, mais son paquet est absent du dossier des mods.",
			"Dieser Mod ist aktiviert, aber sein Paket fehlt im Mod-Ordner.",
			"Questa mod è attiva, ma il suo pacchetto manca dalla cartella delle mod.",
			"Este mod está activado, pero su paquete no está en la carpeta de mods.",
			"Этот мод включён, но его пакета нет в папке модов.",
			"Ten mod jest włączony, ale jego pakietu brakuje w folderze modów.",
			"Tento mód je zapnutý, ale jeho balíček ve složce módů chybí.",
			"Ez a mod be van kapcsolva, de a csomagja hiányzik a modmappából.",
			"この MOD は有効ですが、パッケージが MOD フォルダーにありません。",
			"이 모드는 사용 중이지만 패키지가 모드 폴더에 없습니다.", "此模組已啟用，但模組資料夾中找不到其套件。")
		.Add("REFII_MP_MOD_VERSION_BY", "Version {0} by {1}.", "Version {0} par {1}.", "Version {0} von {1}.",
			"Versione {0} di {1}.", "Versión {0} de {1}.", "Версия {0}, автор: {1}.", "Wersja {0}, autor: {1}.",
			"Verze {0}, autor: {1}.", "{0} verzió, készítette: {1}.", "バージョン {0}、作者: {1}。",
			"버전 {0}, 제작: {1}.", "版本 {0}，作者：{1}。")
		.Add("REFII_MP_MOD_VERSION", "Version {0}.", "Version {0}.", "Version {0}.", "Versione {0}.", "Versión {0}.",
			"Версия {0}.", "Wersja {0}.", "Verze {0}.", "{0} verzió.", "バージョン {0}。", "버전 {0}.", "版本 {0}。")
		.Add("REFII_MP_MOD_BY", "By {0}.", "Par {0}.", "Von {0}.", "Di {0}.", "De {0}.", "Автор: {0}.", "Autor: {0}.",
			"Autor: {0}.", "Készítette: {0}.", "作者: {0}。", "제작: {0}.", "作者：{0}。")
		.Add("REFII_MP_NONE_MODS",
			"Mods are installed and ordered in the launcher's Mods panel.\n\nAnything enabled there is listed here, in load order — the first wins a conflict.",
			"Les mods s'installent et s'ordonnent dans le panneau Mods du lanceur.\n\nTout mod activé là-bas est listé ici, dans l'ordre de chargement — le premier l'emporte en cas de conflit.",
			"Mods werden im Mods-Bereich des Launchers installiert und sortiert.\n\nAlles dort Aktivierte wird hier in Ladereihenfolge aufgeführt — bei einem Konflikt gewinnt der erste.",
			"Le mod si installano e si ordinano nel pannello Mods del launcher.\n\nTutto ciò che è attivo lì è elencato qui, in ordine di caricamento — in caso di conflitto vince la prima.",
			"Los mods se instalan y se ordenan en el panel Mods del lanzador.\n\nTodo lo activado allí aparece aquí, en orden de carga — el primero gana en caso de conflicto.",
			"Моды устанавливаются и упорядочиваются на панели Mods в лаунчере.\n\nВсё включённое там показано здесь в порядке загрузки — при конфликте побеждает первый.",
			"Mody instaluje się i porządkuje w panelu Mods w launcherze.\n\nWszystko, co tam włączono, jest tu wymienione w kolejności wczytywania — w razie konfliktu wygrywa pierwszy.",
			"Módy se instalují a řadí v panelu Mods ve spouštěči.\n\nVše, co je tam zapnuté, je uvedeno tady v pořadí načítání — při konfliktu vyhrává první.",
			"A modokat az indító Mods paneljén lehet telepíteni és sorba rendezni.\n\nAmi ott be van kapcsolva, az itt betöltési sorrendben szerepel — ütközéskor az első nyer.",
			"MOD のインストールと並べ替えは、ランチャーの Mods パネルで行います。\n\nそこで有効にしたものが、読み込み順にここへ表示されます — 競合した場合は先頭が優先されます。",
			"모드는 런처의 Mods 패널에서 설치하고 순서를 정합니다.\n\n거기서 사용하도록 설정한 모드가 불러오기 순서대로 여기에 표시됩니다 — 충돌하면 첫 번째가 우선합니다.",
			"模組在啟動器的 Mods 面板中安裝與排序。\n\n在那裡啟用的模組會依載入順序列在這裡 — 發生衝突時以最前面的為準。")
		.Add("REFII_MP_NONE_FRIENDS",
			"No friends yet.\n\nGive someone your friend code from the row below, and once they add you they appear here with what they are playing.",
			"Pas encore d'amis.\n\nDonnez à quelqu'un votre code ami depuis la ligne ci-dessous ; dès qu'il vous aura ajouté, il apparaîtra ici avec ce à quoi il joue.",
			"Noch keine Freunde.\n\nGib jemandem deinen Freundescode aus der Zeile unten; sobald er dich hinzugefügt hat, erscheint er hier mit dem, was er gerade spielt.",
			"Ancora nessun amico.\n\nDai a qualcuno il tuo codice amico dalla riga qui sotto: quando ti avrà aggiunto, comparirà qui con ciò a cui sta giocando.",
			"Aún no tienes amigos.\n\nDale a alguien tu código de amigo desde la fila de abajo; cuando te añada, aparecerá aquí con lo que está jugando.",
			"Друзей пока нет.\n\nПередайте кому-нибудь свой код друга из строки ниже: когда вас добавят, игрок появится здесь вместе с тем, во что он играет.",
			"Nie masz jeszcze znajomych.\n\nPrzekaż komuś swój kod znajomego z wiersza poniżej; gdy cię doda, pojawi się tutaj wraz z tym, w co gra.",
			"Zatím žádní přátelé.\n\nDej někomu svůj kód přítele z řádku níže; až si tě přidá, objeví se tady i s tím, co právě hraje.",
			"Még nincsenek barátaid.\n\nAdd meg valakinek a barátkódodat az alatta lévő sorból; amint felvett, megjelenik itt azzal együtt, amivel éppen játszik.",
			"フレンドはまだいません。\n\n下の行のフレンドコードを誰かに伝えてください。相手があなたを追加すると、プレイ中のゲームとともにここに表示されます。",
			"아직 친구가 없습니다.\n\n아래 줄의 친구 코드를 다른 사람에게 알려 주십시오. 상대가 나를 추가하면 플레이 중인 게임과 함께 여기에 표시됩니다.",
			"還沒有好友。\n\n請將下一列的好友代碼交給對方；對方新增您之後，就會連同正在玩的遊戲一起出現在這裡。")
		.Add("REFII_MP_NONE_FRIENDS_OFF",
			"RexNet is off, so there are no friends to list.\n\nTurn it on in the launcher's RexNet settings.",
			"RexNet est désactivé : il n'y a donc aucun ami à afficher.\n\nActivez-le dans les paramètres RexNet du lanceur.",
			"RexNet ist aus, daher gibt es keine Freunde anzuzeigen.\n\nSchalte es in den RexNet-Einstellungen des Launchers ein.",
			"RexNet è disattivato, quindi non ci sono amici da elencare.\n\nAttivalo nelle impostazioni RexNet del launcher.",
			"RexNet está desactivado, así que no hay amigos que mostrar.\n\nActívalo en los ajustes de RexNet del lanzador.",
			"RexNet выключен, поэтому список друзей пуст.\n\nВключите его в настройках RexNet в лаунчере.",
			"RexNet jest wyłączony, więc nie ma znajomych do wyświetlenia.\n\nWłącz go w ustawieniach RexNet w launcherze.",
			"RexNet je vypnutý, takže tu nejsou žádní přátelé.\n\nZapni ho v nastavení RexNet ve spouštěči.",
			"A RexNet ki van kapcsolva, ezért nincsenek megjeleníthető barátok.\n\nKapcsold be az indító RexNet-beállításaiban.",
			"RexNet がオフのため、表示できるフレンドがいません。\n\nランチャーの RexNet 設定でオンにしてください。",
			"RexNet이 꺼져 있어 표시할 친구가 없습니다.\n\n런처의 RexNet 설정에서 켜십시오.",
			"RexNet 已關閉，因此沒有可列出的好友。\n\n請在啟動器的 RexNet 設定中開啟。")
		.Add("REFII_MP_NONE_REQUESTS",
			"Nobody has asked to be your friend.\n\nWhen someone adds you by your friend code, their request appears here to accept or dismiss.",
			"Personne n'a demandé à devenir votre ami.\n\nQuand quelqu'un vous ajoute avec votre code ami, sa demande apparaît ici pour être acceptée ou ignorée.",
			"Niemand hat eine Freundschaftsanfrage gestellt.\n\nWenn dich jemand über deinen Freundescode hinzufügt, erscheint die Anfrage hier zum Annehmen oder Verwerfen.",
			"Nessuno ha chiesto la tua amicizia.\n\nQuando qualcuno ti aggiunge con il tuo codice amico, la richiesta compare qui per essere accettata o ignorata.",
			"Nadie ha pedido ser tu amigo.\n\nCuando alguien te añada con tu código de amigo, su solicitud aparecerá aquí para aceptarla o descartarla.",
			"Никто не просился к вам в друзья.\n\nКогда кто-нибудь добавит вас по коду друга, запрос появится здесь, и его можно будет принять или скрыть.",
			"Nikt nie prosił o dodanie do znajomych.\n\nGdy ktoś doda cię za pomocą twojego kodu znajomego, jego prośba pojawi się tutaj do przyjęcia lub pominięcia.",
			"Nikdo tě nepožádal o přátelství.\n\nAž si tě někdo přidá pomocí tvého kódu přítele, jeho žádost se objeví tady a půjde přijmout nebo zahodit.",
			"Senki sem kérte, hogy a barátod lehessen.\n\nHa valaki felvesz a barátkódoddal, a kérelme itt jelenik meg, ahol elfogadhatod vagy elvetheted.",
			"フレンドリクエストはまだありません。\n\n誰かがフレンドコードであなたを追加すると、そのリクエストがここに表示され、承認または無視できます。",
			"친구 요청이 없습니다.\n\n누군가 친구 코드로 나를 추가하면 그 요청이 여기에 표시되며, 수락하거나 무시할 수 있습니다.",
			"還沒有人請求成為您的好友。\n\n有人使用您的好友代碼新增您時，其請求會出現在這裡，供您接受或忽略。")
		.Add("REFII_MP_NONE_INVITES",
			"No invitations.\n\nWhen a friend invites you to their game it appears here, and accepting is how you join.",
			"Aucune invitation.\n\nQuand un ami vous invite dans sa partie, l'invitation apparaît ici ; l'accepter vous fait rejoindre la partie.",
			"Keine Einladungen.\n\nWenn dich ein Freund in sein Spiel einlädt, erscheint die Einladung hier; mit dem Annehmen trittst du bei.",
			"Nessun invito.\n\nQuando un amico ti invita nella sua partita, l'invito compare qui; accettandolo ti unisci.",
			"Sin invitaciones.\n\nCuando un amigo te invite a su partida, aparecerá aquí; al aceptarla te unes.",
			"Приглашений нет.\n\nКогда друг пригласит вас в свою игру, приглашение появится здесь; приняв его, вы присоединитесь.",
			"Brak zaproszeń.\n\nGdy znajomy zaprosi cię do swojej gry, zaproszenie pojawi się tutaj; przyjmując je, dołączasz.",
			"Žádné pozvánky.\n\nAž tě přítel pozve do své hry, pozvánka se objeví tady; přijetím se připojíš.",
			"Nincsenek meghívások.\n\nHa egy barátod meghív a játékába, a meghívó itt jelenik meg; az elfogadásával csatlakozol.",
			"招待はありません。\n\nフレンドがゲームに招待すると、ここに表示されます。承認すると参加します。",
			"초대가 없습니다.\n\n친구가 게임에 초대하면 여기에 표시되며, 수락하면 참가합니다.",
			"沒有邀請。\n\n好友邀請您加入其遊戲時會出現在這裡，接受後即可加入。")
		.Add("REFII_MP_NONE_GAMES",
			"No games found.\n\nPlayers who are hosting appear here on their own.",
			"Aucune partie trouvée.\n\nLes joueurs qui hébergent une partie apparaissent ici d'eux-mêmes.",
			"Keine Spiele gefunden.\n\nSpieler, die ein Spiel leiten, erscheinen hier von selbst.",
			"Nessuna partita trovata.\n\nI giocatori che ospitano una partita compaiono qui da soli.",
			"No se han encontrado partidas.\n\nLos jugadores que alojan una partida aparecen aquí solos.",
			"Игры не найдены.\n\nИгроки, которые ведут игру, появляются здесь сами.",
			"Nie znaleziono gier.\n\nGracze, którzy prowadzą grę, pojawiają się tu sami.",
			"Žádné hry nenalezeny.\n\nHráči, kteří hostují hru, se tu objeví sami.",
			"Nem található játék.\n\nA játékot vezető játékosok maguktól megjelennek itt.",
			"ゲームが見つかりません。\n\nホスト中のプレイヤーは自動的にここへ表示されます。",
			"게임을 찾을 수 없습니다.\n\n호스트 중인 플레이어는 저절로 여기에 표시됩니다.",
			"找不到遊戲。\n\n正在主持遊戲的玩家會自動出現在這裡。")
		.Add("REFII_MP_NONE_GAMES_OFF",
			"RexNet is off, so there are no games to find.\n\nTurn it on in the launcher's RexNet settings.",
			"RexNet est désactivé : il n'y a donc aucune partie à trouver.\n\nActivez-le dans les paramètres RexNet du lanceur.",
			"RexNet ist aus, daher gibt es keine Spiele zu finden.\n\nSchalte es in den RexNet-Einstellungen des Launchers ein.",
			"RexNet è disattivato, quindi non ci sono partite da trovare.\n\nAttivalo nelle impostazioni RexNet del launcher.",
			"RexNet está desactivado, así que no hay partidas que buscar.\n\nActívalo en los ajustes de RexNet del lanzador.",
			"RexNet выключен, поэтому игр не найти.\n\nВключите его в настройках RexNet в лаунчере.",
			"RexNet jest wyłączony, więc nie ma gier do znalezienia.\n\nWłącz go w ustawieniach RexNet w launcherze.",
			"RexNet je vypnutý, takže nejsou žádné hry k nalezení.\n\nZapni ho v nastavení RexNet ve spouštěči.",
			"A RexNet ki van kapcsolva, ezért nincsenek megtalálható játékok.\n\nKapcsold be az indító RexNet-beállításaiban.",
			"RexNet がオフのため、ゲームを探せません。\n\nランチャーの RexNet 設定でオンにしてください。",
			"RexNet이 꺼져 있어 찾을 게임이 없습니다.\n\n런처의 RexNet 설정에서 켜십시오.",
			"RexNet 已關閉，因此沒有可尋找的遊戲。\n\n請在啟動器的 RexNet 設定中開啟。")
		.Add("REFII_MP_NONE_OTHER", "Nothing here yet.", "Rien ici pour l'instant.", "Hier ist noch nichts.",
			"Ancora niente qui.", "Aún no hay nada aquí.", "Здесь пока ничего нет.", "Na razie nic tu nie ma.",
			"Zatím tu nic není.", "Itt még nincs semmi.", "まだ何もありません。", "아직 아무것도 없습니다.",
			"這裡還沒有任何內容。")
		.Add("REFII_MP_ABOUT_STATUS",
			"What you are here for, shown to your friends beside your name.\n\nA steps to the next.",
			"Ce pour quoi vous êtes là, affiché à vos amis à côté de votre nom.\n\nA passe au suivant.",
			"Wofür du hier bist, für deine Freunde neben deinem Namen sichtbar.\n\nA wechselt zum nächsten.",
			"Il motivo per cui sei qui, mostrato ai tuoi amici accanto al tuo nome.\n\nA passa al successivo.",
			"Para qué estás aquí; tus amigos lo ven junto a tu nombre.\n\nA pasa al siguiente.",
			"Зачем вы здесь: друзья видят это рядом с вашим именем.\n\nA — следующий вариант.",
			"Po co tu jesteś — znajomi widzą to obok twojej nazwy.\n\nA przechodzi do następnego.",
			"Proč tu jsi — přátelé to vidí vedle tvého jména.\n\nA přepne na další.",
			"Hogy miért vagy itt — a barátaid a neved mellett látják.\n\nAz A a következőre lép.",
			"ここでの目的です。フレンドにはあなたの名前の横に表示されます。\n\nA で次に切り替えます。",
			"여기 있는 목적으로, 친구에게 내 이름 옆에 표시됩니다.\n\nA로 다음으로 넘어갑니다.",
			"您在此的目的，會顯示在好友看到的您名稱旁。\n\n按 A 切換到下一個。")
		.Add("REFII_MP_ABOUT_GREET", "A greeting your friends see wherever they are playing.\n\nA sends it.",
			"Un salut que vos amis voient où qu'ils jouent.\n\nA l'envoie.",
			"Ein Gruß, den deine Freunde sehen, wo immer sie gerade spielen.\n\nA sendet ihn.",
			"Un saluto che i tuoi amici vedono ovunque stiano giocando.\n\nA lo invia.",
			"Un saludo que tus amigos ven allí donde estén jugando.\n\nA lo envía.",
			"Приветствие, которое друзья увидят, где бы они ни играли.\n\nA — отправить.",
			"Pozdrowienie, które znajomi zobaczą, gdziekolwiek grają.\n\nA je wysyła.",
			"Pozdrav, který přátelé uvidí, ať hrají kdekoli.\n\nA ho pošle.",
			"Üdvözlet, amelyet a barátaid bárhol játszanak is, látnak.\n\nAz A elküldi.",
			"フレンドがどこでプレイしていても表示されるあいさつです。\n\nA で送信します。",
			"친구가 어디서 플레이하든 보게 되는 인사입니다.\n\nA로 보냅니다.",
			"無論好友在哪裡遊玩都會看到的問候。\n\n按 A 傳送。")
		.Add("REFII_MP_ABOUT_JOINABLE",
			"Who can ask to join the game you are playing: anyone, only your friends, or no one (asks are declined as they arrive). Every ask waits for your answer under Invitations.\n\nA steps to the next.",
			"Qui peut demander à rejoindre la partie à laquelle vous jouez : tout le monde, seulement vos amis, ou personne (les demandes sont refusées dès leur arrivée). Chaque demande attend votre réponse dans Invitations.\n\nA passe au suivant.",
			"Wer fragen darf, ob er deinem Spiel beitreten kann: jeder, nur deine Freunde oder niemand (Anfragen werden sofort abgelehnt). Jede Anfrage wartet unter Einladungen auf deine Antwort.\n\nA wechselt zum nächsten.",
			"Chi può chiedere di unirsi alla partita a cui stai giocando: chiunque, solo i tuoi amici, oppure nessuno (le richieste vengono rifiutate appena arrivano). Ogni richiesta attende la tua risposta in Inviti.\n\nA passa al successivo.",
			"Quién puede pedir unirse a la partida que estás jugando: cualquiera, solo tus amigos o nadie (las peticiones se rechazan al llegar). Cada petición espera tu respuesta en Invitaciones.\n\nA pasa al siguiente.",
			"Кто может попроситься в вашу текущую игру: любой игрок, только ваши друзья или никто (запросы отклоняются сразу). Каждый запрос ждёт вашего ответа в разделе «Приглашения».\n\nA — следующий вариант.",
			"Kto może prosić o dołączenie do gry, w którą grasz: każdy, tylko twoi znajomi albo nikt (prośby są od razu odrzucane). Każda prośba czeka na twoją odpowiedź w sekcji Zaproszenia.\n\nA przechodzi do następnego.",
			"Kdo může požádat o připojení ke hře, kterou hraješ: kdokoli, jen tvoji přátelé, nebo nikdo (žádosti se hned odmítají). Každá žádost čeká na tvou odpověď v části Pozvánky.\n\nA přepne na další.",
			"Ki kérheti, hogy csatlakozzon a játékodhoz: bárki, csak a barátaid vagy senki (a kérések azonnal elutasításra kerülnek). Minden kérés a Meghívások részben vár a válaszodra.\n\nAz A a következőre lép.",
			"プレイ中のゲームへの参加をリクエストできる相手です: 誰でも、フレンドのみ、または誰も不可 (リクエストは届いた時点で拒否されます)。どのリクエストも「招待」であなたの返答を待ちます。\n\nA で次に切り替えます。",
			"플레이 중인 게임에 참가를 요청할 수 있는 사람입니다: 누구나, 친구만, 또는 없음 (요청은 도착하는 즉시 거절됩니다). 모든 요청은 초대에서 내 응답을 기다립니다.\n\nA로 다음으로 넘어갑니다.",
			"誰可以請求加入您正在玩的遊戲：任何人、僅限好友，或是無人 (請求一到就會被拒絕)。每項請求都會在「邀請」中等待您的回覆。\n\n按 A 切換到下一個。")
		.Add("REFII_MP_ADD_OFFER", "Copy someone's friend code, then choose this.\n\nA reads your clipboard.",
			"Copiez le code ami de quelqu'un, puis choisissez cette ligne.\n\nA lit votre presse-papiers.",
			"Kopiere den Freundescode von jemandem und wähle dann diese Zeile.\n\nA liest deine Zwischenablage.",
			"Copia il codice amico di qualcuno, poi scegli questa riga.\n\nA legge i tuoi appunti.",
			"Copia el código de amigo de alguien y luego elige esta fila.\n\nA lee tu portapapeles.",
			"Скопируйте чей-нибудь код друга, затем выберите эту строку.\n\nA — прочитать буфер обмена.",
			"Skopiuj czyjś kod znajomego, a potem wybierz ten wiersz.\n\nA odczytuje schowek.",
			"Zkopíruj něčí kód přítele a pak zvol tento řádek.\n\nA přečte schránku.",
			"Másold ki valaki barátkódját, majd válaszd ezt a sort.\n\nAz A beolvassa a vágólapot.",
			"相手のフレンドコードをコピーしてから、これを選んでください。\n\nA でクリップボードを読み取ります。",
			"상대의 친구 코드를 복사한 다음 이 항목을 선택하십시오.\n\nA로 클립보드를 읽습니다.",
			"請先複製對方的好友代碼，再選擇此項目。\n\n按 A 讀取剪貼簿。")
		.Add("REFII_MP_CODE_COPIED", "Copied to your clipboard.", "Copié dans votre presse-papiers.",
			"In deine Zwischenablage kopiert.", "Copiato negli appunti.", "Copiado en tu portapapeles.",
			"Скопировано в буфер обмена.", "Skopiowano do schowka.", "Zkopírováno do schránky.", "A vágólapra másolva.",
			"クリップボードにコピーしました。", "클립보드에 복사했습니다.", "已複製到剪貼簿。")
		.Add("REFII_MP_CODE_COPY", "A copies it to your clipboard.", "A le copie dans votre presse-papiers.",
			"A kopiert ihn in deine Zwischenablage.", "A lo copia negli appunti.", "A lo copia en tu portapapeles.",
			"A — скопировать в буфер обмена.", "A kopiuje go do schowka.", "A ho zkopíruje do schránky.",
			"Az A a vágólapra másolja.", "A でクリップボードにコピーします。", "A로 클립보드에 복사합니다.",
			"按 A 複製到剪貼簿。")
		.Add("REFII_MP_CODE_NONE",
			"RexNet is not up, so there is no friend code yet.\n\nTurn it on in the launcher's RexNet settings.",
			"RexNet n'est pas démarré : il n'y a donc pas encore de code ami.\n\nActivez-le dans les paramètres RexNet du lanceur.",
			"RexNet läuft nicht, daher gibt es noch keinen Freundescode.\n\nSchalte es in den RexNet-Einstellungen des Launchers ein.",
			"RexNet non è attivo, quindi non c'è ancora un codice amico.\n\nAttivalo nelle impostazioni RexNet del launcher.",
			"RexNet no está en marcha, así que aún no hay código de amigo.\n\nActívalo en los ajustes de RexNet del lanzador.",
			"RexNet не запущен, поэтому кода друга пока нет.\n\nВключите его в настройках RexNet в лаунчере.",
			"RexNet nie działa, więc nie ma jeszcze kodu znajomego.\n\nWłącz go w ustawieniach RexNet w launcherze.",
			"RexNet neběží, takže zatím není žádný kód přítele.\n\nZapni ho v nastavení RexNet ve spouštěči.",
			"A RexNet nem fut, ezért még nincs barátkód.\n\nKapcsold be az indító RexNet-beállításaiban.",
			"RexNet が起動していないため、フレンドコードはまだありません。\n\nランチャーの RexNet 設定でオンにしてください。",
			"RexNet이 실행되고 있지 않아 아직 친구 코드가 없습니다.\n\n런처의 RexNet 설정에서 켜십시오.",
			"RexNet 尚未啟動，因此還沒有好友代碼。\n\n請在啟動器的 RexNet 設定中開啟。")
		.Add("REFII_MP_STATUS_EXPLORING", "Exploring", "Exploration", "Auf Erkundung", "In esplorazione", "Explorando",
			"Исследую мир", "Zwiedzam świat", "Na průzkumu", "Felfedezek", "探索中", "탐험 중", "探索中")
		.Add("REFII_MP_STATUS_COOP", "Looking for co-op", "Cherche une partie en coopération", "Suche Koop-Partner",
			"Cerco una partita cooperativa", "Busco partida cooperativa", "Ищу совместную игру",
			"Szukam gry we współpracy", "Hledám spoluhráče", "Kooperatív játékot keresek", "協力プレイ募集中",
			"협동 게임 구함", "尋找合作伙伴")
		.Add("REFII_MP_STATUS_TRADING", "Trading", "Commerce", "Handel", "Commercio", "Comerciando", "Торгую",
			"Handluję", "Obchoduji", "Kereskedem", "取引中", "거래 중", "交易中")
		.Add("REFII_MP_STATUS_GIFTS", "Giving gifts", "Offre des cadeaux", "Verschenke Geschenke", "Faccio regali",
			"Haciendo regalos", "Дарю подарки", "Rozdaję prezenty", "Rozdávám dary", "Ajándékozok",
			"ギフトを贈っています", "선물 주는 중", "贈送禮物")
		.Add("REFII_MP_GREET_WAVE", "Wave", "Signe de la main", "Winken", "Saluto con la mano", "Saludar con la mano",
			"Помахать рукой", "Pomachanie", "Zamávání", "Integetés", "手を振る", "손 흔들기", "揮手")
		.Add("REFII_MP_GREET_JOIN", "Come and join me", "Rejoignez-moi", "Komm zu mir", "Vieni da me", "Ven conmigo",
			"Присоединяйся ко мне", "Dołącz do mnie", "Přidej se ke mně", "Gyere, csatlakozz", "一緒に遊ぼう",
			"함께해요", "來加入我吧")
		.Add("REFII_MP_GREET_THANKS", "Thank you", "Merci", "Danke", "Grazie", "Gracias", "Спасибо", "Dziękuję",
			"Děkuji", "Köszönöm", "ありがとう", "고마워요", "謝謝")
		.Add("REFII_MP_GREET_WELL_MET", "Well met", "Heureuse rencontre", "Sei gegrüßt", "Ben trovato", "Bien hallado",
			"Приветствую", "Miło cię spotkać", "Buď zdráv", "Jó, hogy látlak", "ごきげんよう", "반가워요", "幸會")
		.Add("REFII_MP_HEARD_WAVE", "{0} waves to you.", "{0} vous fait signe de la main.", "{0} winkt dir zu.",
			"{0} ti saluta con la mano.", "{0} te saluda con la mano.", "{0} машет вам рукой.", "{0} macha do ciebie.",
			"{0} ti mává.", "{0} integet neked.", "{0} が手を振っています。", "{0} 님이 손을 흔듭니다.",
			"{0} 向您揮手。")
		.Add("REFII_MP_HEARD_JOIN", "{0} would like you to join them.", "{0} aimerait que vous veniez jouer avec lui.",
			"{0} möchte, dass du dazukommst.", "{0} vorrebbe che ti unissi alla sua partita.",
			"{0} quiere que te unas a su partida.", "{0} зовёт вас к себе.", "{0} zaprasza cię do siebie.",
			"{0} tě zve k sobě.", "{0} szeretné, ha csatlakoznál hozzá.", "{0} が一緒に遊びたがっています。",
			"{0} 님이 함께하기를 원합니다.", "{0} 希望您加入。")
		.Add("REFII_MP_HEARD_THANKS", "{0} says thank you.", "{0} vous dit merci.", "{0} sagt Danke.",
			"{0} ti ringrazia.", "{0} te da las gracias.", "{0} благодарит вас.", "{0} dziękuje ci.", "{0} ti děkuje.",
			"{0} köszönetet mond.", "{0} がお礼を言っています。", "{0} 님이 고마워합니다.", "{0} 向您道謝。")
		.Add("REFII_MP_HEARD_WELL_MET", "{0} says well met, hero.", "{0} vous salue, Héros.", "{0} grüßt dich, Held.",
			"{0} ti saluta, Eroe.", "{0} te saluda, Héroe.", "{0} приветствует вас, Герой.",
			"{0} pozdrawia cię, Bohaterze.", "{0} tě zdraví, Hrdino.", "{0} üdvözöl, Hős.",
			"{0} があいさつしています、ヒーロー。", "{0} 님이 인사합니다, 영웅이여.", "{0} 向您致意，英雄。")
		.Add("REFII_MP_A_FRIEND", "A friend", "Un ami", "Ein Freund", "Un amico", "Un amigo", "Друг", "Znajomy",
			"Přítel", "Egy barát", "フレンド", "친구", "好友")
		.Add("REFII_MP_DISCORD_PLAYER", "A Discord player", "Un joueur Discord", "Ein Discord-Spieler",
			"Un giocatore Discord", "Un jugador de Discord", "Игрок Discord", "Gracz z Discorda", "Hráč z Discordu",
			"Egy Discord-játékos", "Discord のプレイヤー", "Discord 플레이어", "Discord 玩家")
		.Add("REFII_MP_STATUS_NOW", "Your status is now: {0}.", "Votre statut est désormais : {0}.",
			"Dein Status ist jetzt: {0}.", "Il tuo stato ora è: {0}.", "Tu estado ahora es: {0}.",
			"Ваш статус теперь: {0}.", "Twój status to teraz: {0}.", "Tvůj stav je teď: {0}.",
			"Az állapotod mostantól: {0}.", "ステータスを変更しました: {0}。", "내 상태가 변경되었습니다: {0}.",
			"您的狀態現在是：{0}。")
		.Add("REFII_MP_STATE_NOT_MUTUAL", "online — has not added you back", "en ligne — ne vous a pas ajouté en retour",
			"online — hat dich nicht zurück hinzugefügt", "online — non ti ha aggiunto a sua volta",
			"en línea — no te ha agregado", "в сети — не добавил вас в ответ", "online — nie dodał cię do znajomych",
			"online — nepřidal si tě zpět", "online — nem jelölt vissza", "オンライン — あなたをフレンドに追加していません",
			"온라인 — 상대가 나를 친구로 추가하지 않았습니다", "在線上 — 對方尚未將您加為好友")
		.Add("REFII_MP_FRIEND_NOT_MUTUAL",
			"Online, but their game does not list you as a friend, so it shares nothing with you.\n\nAsk them to add your friend code.",
			"En ligne, mais sa partie ne vous compte pas parmi ses amis et ne partage donc rien avec vous.\n\nDemandez-lui d'ajouter votre code ami.",
			"Online, aber sein Spiel führt dich nicht als Freund und teilt deshalb nichts mit dir.\n\nBitte ihn, deinen Freundescode hinzuzufügen.",
			"Online, ma il suo gioco non ti elenca tra gli amici, quindi non condivide nulla con te.\n\nChiedigli di aggiungere il tuo codice amico.",
			"En línea, pero su juego no te tiene como amigo, así que no comparte nada contigo.\n\nPídele que añada tu código de amigo.",
			"В сети, но в его игре вас нет в списке друзей, поэтому она ничего вам не сообщает.\n\nПопросите его добавить ваш код друга.",
			"Online, ale jego gra nie ma cię na liście znajomych, więc niczego ci nie udostępnia.\n\nPoproś, aby dodał twój kod znajomego.",
			"Online, ale jeho hra tě nemá mezi přáteli, takže s tebou nic nesdílí.\n\nPožádej ho, ať přidá tvůj kód přítele.",
			"Online, de a játéka nem tart nyilván barátként, ezért semmit sem oszt meg veled.\n\nKérd meg, hogy adja hozzá a barátkódodat.",
			"オンラインですが、相手のゲームではあなたがフレンドに登録されていないため、何も共有されません。\n\nあなたのフレンドコードを追加してもらってください。",
			"온라인이지만 상대의 게임에 내가 친구로 등록되어 있지 않아 아무것도 공유되지 않습니다.\n\n내 친구 코드를 추가해 달라고 요청하세요.",
			"在線上，但對方的遊戲未將您列為好友，因此不會與您分享任何資訊。\n\n請對方加入您的好友代碼。")
		.Add("REFII_MP_WANTS_TO_JOIN", "{0} wants to join your game", "{0} veut rejoindre votre partie",
			"{0} möchte deinem Spiel beitreten", "{0} vuole unirsi alla tua partita", "{0} quiere unirse a tu partida",
			"{0} хочет присоединиться к вашей игре", "{0} chce dołączyć do twojej gry", "{0} se chce připojit k tvé hře",
			"{0} csatlakozna a játékodhoz", "{0} があなたのゲームへの参加を希望しています", "{0} 님이 내 게임에 참가하려고 합니다", "{0} 想加入您的遊戲")
		.Add("REFII_MP_TOAST_ANSWER", "Answer it in Multiplayer, under Invitations.",
			"Répondez dans Multijoueur, rubrique Invitations.", "Antworte unter Mehrspieler, Einladungen.",
			"Rispondi in Multigiocatore, alla voce Inviti.", "Responde en Multijugador, en Invitaciones.",
			"Ответить можно в разделе «Сетевая игра» → «Приглашения».",
			"Odpowiedz w menu Gra wieloosobowa, w sekcji Zaproszenia.",
			"Odpovědět můžeš v nabídce Hra více hráčů, v části Pozvánky.",
			"Válaszolni a Többjátékos mód Meghívások részében tudsz.", "マルチプレイの「招待」で返答してください。", "멀티플레이어의 초대에서 응답하세요.",
			"請在「多人遊戲」的「邀請」中回覆。")
		.Add("REFII_MP_ABOUT_JOINREQ", "They ask to join your game.\n\nA lets them in: they get your invitation and join.",
			"Ce joueur demande à rejoindre votre partie.\n\nA l'accepte : il reçoit votre invitation et vous rejoint.",
			"Dieser Spieler möchte deinem Spiel beitreten.\n\nA lässt ihn herein: Er erhält deine Einladung und tritt bei.",
			"Questo giocatore chiede di unirsi alla tua partita.\n\nA lo fa entrare: riceve il tuo invito e si unisce.",
			"Este jugador pide unirse a tu partida.\n\nA lo deja entrar: recibe tu invitación y se une.",
			"Игрок просит присоединиться к вашей игре.\n\nA — впустить: он получит ваше приглашение и присоединится.",
			"Ten gracz prosi o dołączenie do twojej gry.\n\nA go wpuszcza: dostaje twoje zaproszenie i dołącza.",
			"Tento hráč žádá o připojení k tvé hře.\n\nA ho pustí: dostane tvou pozvánku a připojí se.",
			"Ez a játékos csatlakozna a játékodhoz.\n\nAz A beengedi: megkapja a meghívódat, és csatlakozik.",
			"このプレイヤーがあなたのゲームへの参加をリクエストしています。\n\nA で許可すると、招待が届いて参加します。", "이 플레이어가 내 게임 참가를 요청했습니다.\n\nA로 허락하면 초대를 받고 참가합니다.",
			"這位玩家請求加入您的遊戲。\n\n按 A 同意後，對方會收到您的邀請並加入。")
		.Add("REFII_MP_ABOUT_JOINREQ_NO", "Turns the request down. They are told, and can ask again.",
			"Refuse la demande. Le joueur en est informé et peut redemander.",
			"Lehnt die Anfrage ab. Der Spieler erfährt es und kann erneut fragen.",
			"Rifiuta la richiesta. Il giocatore viene avvisato e può chiedere di nuovo.",
			"Rechaza la petición. Se le avisa y puede volver a pedirlo.",
			"Отклонить запрос. Игрок узнает об этом и сможет попросить снова.",
			"Odrzuca prośbę. Gracz się o tym dowie i może poprosić ponownie.",
			"Odmítne žádost. Hráč se to dozví a může požádat znovu.",
			"Elutasítja a kérést. A játékos értesül róla, és újra kérheti.", "リクエストを断ります。相手に通知され、もう一度リクエストできます。",
			"요청을 거절합니다. 상대에게 알려지며 다시 요청할 수 있습니다.", "拒絕這項請求。對方會收到通知，並可再次請求。")
		.Add("REFII_MP_ASK_WAITING", "Request sent. Waiting for {0} to answer.",
			"Demande envoyée. En attente de la réponse de {0}.", "Anfrage gesendet. Warte auf die Antwort von {0}.",
			"Richiesta inviata. In attesa della risposta di {0}.", "Petición enviada. Esperando la respuesta de {0}.",
			"Запрос отправлен. Ждём ответа от {0}.", "Prośba wysłana. Czekasz na odpowiedź gracza {0}.",
			"Žádost odeslána. Čeká se na odpověď hráče {0}.", "Kérés elküldve. Várakozás {0} válaszára.",
			"リクエストを送信しました。{0} の返答を待っています。", "요청을 보냈습니다. {0} 님의 응답을 기다리는 중입니다.", "已送出請求，正在等待 {0} 回覆。")
		.Add("REFII_MP_ASK_ACCEPTED", "{0} let you in. Joining their game.", "{0} a accepté. Connexion à sa partie.",
			"{0} hat zugestimmt. Du trittst dem Spiel bei.", "{0} ha accettato. Ingresso nella sua partita.",
			"{0} ha aceptado. Uniéndote a su partida.", "{0} согласился. Подключение к его игре.",
			"{0} się zgodził. Dołączanie do gry.", "{0} souhlasil. Připojuješ se k jeho hře.",
			"{0} beengedett. Csatlakozás a játékához.", "{0} が許可しました。ゲームに参加しています。", "{0} 님이 허락했습니다. 게임에 참가하는 중입니다.",
			"{0} 已同意，正在加入對方的遊戲。")
		.Add("REFII_MP_ASK_DECLINED", "{0} declined your request.", "{0} a refusé votre demande.",
			"{0} hat deine Anfrage abgelehnt.", "{0} ha rifiutato la tua richiesta.", "{0} ha rechazado tu petición.",
			"{0} отклонил ваш запрос.", "{0} odrzucił twoją prośbę.", "{0} tvou žádost odmítl.",
			"{0} elutasította a kérésedet.", "{0} がリクエストを断りました。", "{0} 님이 요청을 거절했습니다.", "{0} 拒絕了您的請求。")
		.Add("REFII_MP_INVITE_WAS_DECLINED", "{0} declined your invitation.", "{0} a refusé votre invitation.",
			"{0} hat deine Einladung abgelehnt.", "{0} ha rifiutato il tuo invito.", "{0} ha rechazado tu invitación.",
			"{0} отклонил ваше приглашение.", "{0} odrzucił twoje zaproszenie.", "{0} tvou pozvánku odmítl.",
			"{0} elutasította a meghívásodat.", "{0} が招待を断りました。", "{0} 님이 초대를 거절했습니다.", "{0} 拒絕了您的邀請。")
		.Add("REFII_MP_OTHER_GAME", "{0} is playing {1}, a different game, so you cannot play together.",
			"{0} joue à {1}, un autre jeu : vous ne pouvez pas jouer ensemble.",
			"{0} spielt {1}, ein anderes Spiel. Ihr könnt nicht zusammen spielen.",
			"{0} sta giocando a {1}, un altro gioco: non potete giocare insieme.",
			"{0} está jugando a {1}, otro juego, así que no podéis jugar juntos.",
			"{0} играет в {1} — это другая игра, поэтому вы не можете играть вместе.",
			"{0} gra w {1}, inną grę, więc nie możecie grać razem.", "{0} hraje {1}, jinou hru, takže spolu hrát nemůžete.",
			"{0} a(z) {1} játékkal játszik, ami egy másik játék, így nem játszhattok együtt.",
			"{0} は別のゲーム（{1}）をプレイしているため、一緒にプレイできません。",
			"{0} 님은 다른 게임({1})을 플레이 중이므로 함께 플레이할 수 없습니다.", "{0} 正在玩另一款遊戲（{1}），因此無法一起遊戲。")
		.Add("REFII_MP_ASK_ALREADY_IN", "You are already playing with {0}.", "Vous jouez déjà avec {0}.",
			"Du spielst bereits mit {0}.", "Stai già giocando con {0}.", "Ya estás jugando con {0}.",
			"Вы уже играете с {0}.", "Już grasz z graczem {0}.", "Už hraješ s hráčem {0}.",
			"Már együtt játszol vele: {0}.", "すでに {0} と一緒にプレイしています。", "이미 {0} 님과 함께 플레이 중입니다.",
			"您已經在和 {0} 一起遊戲。")
		.Add("REFII_MP_ASK_LAPSED", "{0} did not answer your request in time.",
			"{0} n'a pas répondu à temps à votre demande.", "{0} hat nicht rechtzeitig auf deine Anfrage geantwortet.",
			"{0} non ha risposto in tempo alla tua richiesta.", "{0} no respondió a tiempo a tu petición.",
			"{0} не ответил на ваш запрос вовремя.", "{0} nie odpowiedział na czas na twoją prośbę.",
			"{0} na tvou žádost neodpověděl včas.", "{0} nem válaszolt időben a kérésedre.", "{0} から時間内に返答がありませんでした。",
			"{0} 님이 제시간에 응답하지 않았습니다.", "{0} 未及時回覆您的請求。")
		.Add("REFII_MP_ASK_UNDELIVERED", "Your request did not reach {0}. Their game may be an older version.",
			"Votre demande n'a pas atteint {0}. Sa partie est peut-être une version plus ancienne.",
			"Deine Anfrage hat {0} nicht erreicht. Vielleicht läuft dort eine ältere Version.",
			"La tua richiesta non ha raggiunto {0}. Forse usa una versione precedente.",
			"Tu petición no llegó a {0}. Puede que use una versión anterior.",
			"Запрос не дошёл до {0}. Возможно, у него более старая версия.",
			"Prośba nie dotarła do gracza {0}. Może ma starszą wersję gry.",
			"Žádost se k hráči {0} nedostala. Možná má starší verzi.",
			"A kérésed nem jutott el hozzá: {0}. Lehet, hogy régebbi verziót használ.",
			"リクエストが {0} に届きませんでした。相手のゲームが古いバージョンかもしれません。", "요청이 {0} 님에게 전달되지 않았습니다. 상대의 게임이 이전 버전일 수 있습니다.",
			"您的請求未送達 {0}。對方的遊戲可能是較舊的版本。")
		.Add("REFII_MP_ASK_NOT_PLAYING", "They are not in a game right now, so there is nothing to join.",
			"Ce joueur n'est pas en partie pour l'instant : il n'y a rien à rejoindre.",
			"Der Spieler ist gerade in keinem Spiel, also gibt es nichts zum Beitreten.",
			"Al momento non è in partita, quindi non c'è nulla a cui unirsi.",
			"Ahora no está en ninguna partida, así que no hay nada a lo que unirse.",
			"Сейчас он не в игре, присоединяться не к чему.", "Ten gracz nie jest teraz w grze, więc nie ma do czego dołączyć.",
			"Hráč teď není ve hře, takže není k čemu se připojit.", "Most nincs játékban, így nincs mihez csatlakozni.",
			"相手は現在ゲーム中ではないため、参加できません。", "상대가 지금 게임 중이 아니어서 참가할 수 없습니다.", "對方目前不在遊戲中，因此無法加入。")
		.Add("REFII_MP_ASK_NOT_SENT", "That request could not be sent — RexNet is not up.",
			"Cette demande n'a pas pu être envoyée : RexNet n'est pas actif.",
			"Die Anfrage konnte nicht gesendet werden – RexNet läuft nicht.",
			"Impossibile inviare la richiesta: RexNet non è attivo.", "No se pudo enviar la petición: RexNet no está activo.",
			"Не удалось отправить запрос: RexNet не запущен.", "Nie udało się wysłać prośby — RexNet nie działa.",
			"Žádost se nepodařilo odeslat — RexNet neběží.", "A kérést nem sikerült elküldeni – a RexNet nem fut.",
			"リクエストを送信できませんでした。RexNet が動作していません。", "요청을 보낼 수 없습니다. RexNet이 실행 중이 아닙니다.", "無法送出請求：RexNet 未啟動。")
		.Add("REFII_MP_LET_IN", "Invitation sent. {0} joins when their game is ready.",
			"Invitation envoyée. {0} vous rejoindra dès que sa partie sera prête.",
			"Einladung gesendet. {0} tritt bei, sobald das Spiel bereit ist.",
			"Invito inviato. {0} si unirà appena la sua partita sarà pronta.",
			"Invitación enviada. {0} se unirá cuando su partida esté lista.",
			"Приглашение отправлено. {0} присоединится, когда его игра будет готова.",
			"Zaproszenie wysłane. {0} dołączy, gdy jego gra będzie gotowa.",
			"Pozvánka odeslána. {0} se připojí, až bude jeho hra připravená.",
			"Meghívó elküldve. {0} csatlakozik, amint kész a játéka.", "招待を送信しました。準備ができ次第 {0} が参加します。",
			"초대를 보냈습니다. 준비가 되면 {0} 님이 참가합니다.", "已送出邀請。{0} 準備好後就會加入。")
		.Add("REFII_MP_LET_IN_NOT_HOSTING", "Load your game first, then let them in.",
			"Chargez d'abord votre partie, puis acceptez-le.", "Lade zuerst dein Spiel und lass ihn dann herein.",
			"Carica prima la tua partita, poi fallo entrare.", "Carga primero tu partida y luego déjalo entrar.",
			"Сначала загрузите игру, затем впустите его.", "Najpierw wczytaj grę, potem go wpuść.",
			"Nejdřív nahraj svou hru, pak ho pusť dovnitř.", "Előbb töltsd be a játékodat, aztán engedd be.",
			"先にゲームをロードしてから許可してください。", "먼저 게임을 불러온 다음 허락하세요.", "請先載入您的遊戲，再讓對方加入。")
		.Add("REFII_MP_LET_IN_FULL", "Someone is already playing with you.", "Quelqu'un joue déjà avec vous.",
			"Es spielt bereits jemand mit dir.", "Qualcuno sta già giocando con te.", "Ya hay alguien jugando contigo.",
			"С вами уже кто-то играет.", "Ktoś już z tobą gra.", "Už s tebou někdo hraje.", "Már játszik veled valaki.",
			"すでに他のプレイヤーと一緒にプレイしています。", "이미 다른 플레이어와 함께 플레이 중입니다.", "已經有人和您一起遊戲。")
		.Add("REFII_MP_ASK_TURNED_DOWN", "You turned down {0}'s request.", "Vous avez refusé la demande de {0}.",
			"Du hast die Anfrage von {0} abgelehnt.", "Hai rifiutato la richiesta di {0}.", "Has rechazado la petición de {0}.",
			"Вы отклонили запрос {0}.", "Odrzucono prośbę gracza {0}.", "Odmítl jsi žádost hráče {0}.",
			"Elutasítottad {0} kérését.", "{0} のリクエストを断りました。", "{0} 님의 요청을 거절했습니다.", "您已拒絕 {0} 的請求。")
		.Add("REFII_MP_ASK_GONE", "That request is no longer waiting.", "Cette demande n'est plus en attente.",
			"Diese Anfrage wartet nicht mehr.", "Questa richiesta non è più in attesa.", "Esa petición ya no está pendiente.",
			"Этот запрос больше не ожидает ответа.", "Ta prośba już nie czeka na odpowiedź.",
			"Tato žádost už nečeká na odpověď.", "Ez a kérés már nem vár válaszra.", "このリクエストはもう有効ではありません。",
			"이 요청은 더 이상 대기 중이 아닙니다.", "這項請求已不再等待回覆。")
		.Add("REFII_MP_INVITE_TO_GAME", "Invite to my game", "Inviter dans ma partie", "In mein Spiel einladen",
			"Invita alla mia partita", "Invitar a mi partida", "Пригласить в мою игру", "Zaproś do mojej gry",
			"Pozvat do mé hry", "Meghívás a játékomba", "自分のゲームに招待", "내 게임에 초대", "邀請加入我的遊戲")
		.Add("REFII_MP_ABOUT_INVITE_FRIEND",
			"Invites {0} to the game you are playing.\n\nThey are told, and join once they accept under their Invitations.",
			"Invite {0} dans la partie à laquelle vous jouez.\n\nCe joueur est prévenu et vous rejoint dès qu'il accepte dans ses Invitations.",
			"Lädt {0} in das Spiel ein, das du gerade spielst.\n\nDer Spieler wird benachrichtigt und tritt bei, sobald er unter Einladungen annimmt.",
			"Invita {0} alla partita a cui stai giocando.\n\nViene avvisato e si unisce appena accetta nei suoi Inviti.",
			"Invita a {0} a la partida que estás jugando.\n\nSe le avisa y se une en cuanto acepte en sus Invitaciones.",
			"Пригласить {0} в вашу текущую игру.\n\nОн получит уведомление и присоединится, когда примет приглашение в разделе «Приглашения».",
			"Zaprasza gracza {0} do gry, w którą grasz.\n\nDostanie powiadomienie i dołączy, gdy przyjmie zaproszenie w sekcji Zaproszenia.",
			"Pozve hráče {0} do hry, kterou hraješ.\n\nDostane upozornění a připojí se, až pozvánku přijme v části Pozvánky.",
			"Meghívja {0} játékost a játékba, amellyel játszol.\n\nÉrtesítést kap, és csatlakozik, amint elfogadja a Meghívások részben.",
			"{0} をプレイ中のゲームに招待します。\n\n相手に通知が届き、「招待」で承諾すると参加します。", "{0} 님을 플레이 중인 게임에 초대합니다.\n\n상대에게 알림이 가며, 초대에서 수락하면 참가합니다.",
			"邀請 {0} 加入您正在玩的遊戲。\n\n對方會收到通知，在「邀請」中接受後即會加入。")
		.Add("REFII_MP_INVITE_SENT", "Invitation sent to {0}. They join once they accept it.",
			"Invitation envoyée à {0}. Ce joueur vous rejoindra dès qu'il l'acceptera.",
			"Einladung an {0} gesendet. Der Spieler tritt bei, sobald er sie annimmt.",
			"Invito inviato a {0}. Si unirà appena lo accetterà.", "Invitación enviada a {0}. Se unirá en cuanto la acepte.",
			"Приглашение отправлено: {0}. Он присоединится, когда примет его.",
			"Zaproszenie wysłane do gracza {0}. Dołączy, gdy je przyjmie.",
			"Pozvánka odeslána hráči {0}. Připojí se, až ji přijme.", "Meghívó elküldve: {0}. Csatlakozik, amint elfogadja.",
			"{0} に招待を送信しました。承諾すると参加します。", "{0} 님에게 초대를 보냈습니다. 수락하면 참가합니다.", "已向 {0} 送出邀請。對方接受後即會加入。")
		.Add("REFII_MP_INVITE_NOT_HOSTING", "Load your game first, then invite them.",
			"Chargez d'abord votre partie, puis invitez-le.", "Lade zuerst dein Spiel und lade ihn dann ein.",
			"Carica prima la tua partita, poi invitalo.", "Carga primero tu partida y luego invítalo.",
			"Сначала загрузите игру, затем пригласите его.", "Najpierw wczytaj grę, potem go zaproś.",
			"Nejdřív nahraj svou hru, pak ho pozvi.", "Előbb töltsd be a játékodat, aztán hívd meg.", "先にゲームをロードしてから招待してください。",
			"먼저 게임을 불러온 다음 초대하세요.", "請先載入您的遊戲，再邀請對方。")
		.Add("REFII_MP_INVITE_NOT_SENT", "That invitation could not be sent — RexNet is not up.",
			"Cette invitation n'a pas pu être envoyée : RexNet n'est pas actif.",
			"Die Einladung konnte nicht gesendet werden – RexNet läuft nicht.",
			"Impossibile inviare l'invito: RexNet non è attivo.", "No se pudo enviar la invitación: RexNet no está activo.",
			"Не удалось отправить приглашение: RexNet не запущен.", "Nie udało się wysłać zaproszenia — RexNet nie działa.",
			"Pozvánku se nepodařilo odeslat — RexNet neběží.", "A meghívót nem sikerült elküldeni – a RexNet nem fut.",
			"招待を送信できませんでした。RexNet が動作していません。", "초대를 보낼 수 없습니다. RexNet이 실행 중이 아닙니다.", "無法送出邀請：RexNet 未啟動。")
		.Add("REFII_MP_JOINMODE_ANYONE_NOW", "Anyone can now ask to join your game. You answer each ask under Invitations.",
			"Tout le monde peut désormais demander à rejoindre votre partie. Vous répondez à chaque demande dans Invitations.",
			"Jeder kann jetzt fragen, ob er deinem Spiel beitreten darf. Du beantwortest jede Anfrage unter Einladungen.",
			"Ora chiunque può chiedere di unirsi alla tua partita. Rispondi a ogni richiesta in Inviti.",
			"Ahora cualquiera puede pedir unirse a tu partida. Respondes a cada petición en Invitaciones.",
			"Теперь любой может попроситься в вашу игру. Каждый запрос вы решаете в разделе «Приглашения».",
			"Teraz każdy może prosić o dołączenie do twojej gry. Na każdą prośbę odpowiadasz w sekcji Zaproszenia.",
			"Teď může o připojení k tvé hře požádat kdokoli. Na každou žádost odpovídáš v části Pozvánky.",
			"Mostantól bárki kérheti, hogy csatlakozzon a játékodhoz. Minden kérésre a Meghívások részben válaszolsz.",
			"誰でもあなたのゲームへの参加をリクエストできるようになりました。各リクエストには「招待」で返答します。", "이제 누구나 내 게임에 참가를 요청할 수 있습니다. 각 요청에는 초대에서 응답합니다.",
			"現在任何人都能請求加入您的遊戲。每項請求都在「邀請」中回覆。")
		.Add("REFII_MP_JOINMODE_INVITES_NOW",
			"Only your friends can ask to join now; other asks are declined. You answer each ask under Invitations.",
			"Seuls vos amis peuvent désormais demander à vous rejoindre ; les autres demandes sont refusées. Vous répondez à chaque demande dans Invitations.",
			"Nur deine Freunde können jetzt fragen, ob sie beitreten dürfen; andere Anfragen werden abgelehnt. Du beantwortest jede Anfrage unter Einladungen.",
			"Ora solo i tuoi amici possono chiedere di unirsi; le altre richieste vengono rifiutate. Rispondi a ogni richiesta in Inviti.",
			"Ahora solo tus amigos pueden pedir unirse; las demás peticiones se rechazan. Respondes a cada petición en Invitaciones.",
			"Теперь попроситься к вам могут только друзья; остальные запросы отклоняются. Каждый запрос вы решаете в разделе «Приглашения».",
			"Teraz tylko twoi znajomi mogą prosić o dołączenie; inne prośby są odrzucane. Na każdą prośbę odpowiadasz w sekcji Zaproszenia.",
			"Teď můžou o připojení žádat jen tvoji přátelé; ostatní žádosti se odmítají. Na každou žádost odpovídáš v části Pozvánky.",
			"Mostantól csak a barátaid kérhetik a csatlakozást; a többi kérés elutasításra kerül. Minden kérésre a Meghívások részben válaszolsz.",
			"参加をリクエストできるのはフレンドのみになりました。それ以外のリクエストは拒否されます。各リクエストには「招待」で返答します。",
			"이제 친구만 참가를 요청할 수 있으며, 다른 요청은 거절됩니다. 각 요청에는 초대에서 응답합니다.", "現在只有好友能請求加入，其他請求會被拒絕。每項請求都在「邀請」中回覆。")
		.Add("REFII_MP_JOINMODE_NO_ONE_NOW",
			"No one can ask to join now; every ask is declined. You can still invite a friend.",
			"Plus personne ne peut demander à vous rejoindre ; chaque demande est refusée. Vous pouvez toujours inviter un ami.",
			"Niemand kann jetzt fragen, ob er beitreten darf; jede Anfrage wird abgelehnt. Du kannst weiterhin Freunde einladen.",
			"Ora nessuno può chiedere di unirsi; ogni richiesta viene rifiutata. Puoi comunque invitare un amico.",
			"Ahora nadie puede pedir unirse; todas las peticiones se rechazan. Aún puedes invitar a un amigo.",
			"Теперь никто не может попроситься к вам; все запросы отклоняются. Пригласить друга по-прежнему можно.",
			"Teraz nikt nie może prosić o dołączenie; każda prośba jest odrzucana. Nadal możesz zaprosić znajomego.",
			"Teď nikdo nemůže žádat o připojení; každá žádost se odmítne. Přítele můžeš pozvat i tak.",
			"Mostantól senki sem kérheti a csatlakozást; minden kérés elutasításra kerül. Barátot továbbra is meghívhatsz.",
			"誰も参加をリクエストできなくなりました。すべてのリクエストは拒否されます。フレンドを招待することはできます。", "이제 아무도 참가를 요청할 수 없으며, 모든 요청은 거절됩니다. 친구 초대는 계속할 수 있습니다.",
			"現在無人能請求加入，所有請求都會被拒絕。您仍可邀請好友。")
		.Add("REFII_MP_TOAST_ANSWER_F3", "Press Back now to answer it, or later in Settings, under Invitations.",
			"Appuyez sur Retour pour répondre maintenant, ou plus tard dans Paramètres, rubrique Invitations.",
			"Drücke jetzt Zurück, um zu antworten, oder später unter Einstellungen, Einladungen.",
			"Premi Indietro per rispondere ora, oppure più tardi in Impostazioni, alla voce Inviti.",
			"Pulsa Atrás para responder ahora, o más tarde en Ajustes, en Invitaciones.",
			"Нажмите «Назад», чтобы ответить сейчас, или позже в разделе «Настройки» → «Приглашения».",
			"Naciśnij Wstecz, aby odpowiedzieć teraz, lub później w Ustawieniach, w sekcji Zaproszenia.",
			"Stiskni Zpět a odpověz hned, nebo později v Nastavení, v části Pozvánky.",
			"Nyomd meg a Vissza gombot a válaszhoz, vagy később a Beállítások Meghívások részében.",
			"今すぐ返答するには Back を押してください。あとで「設定」の「招待」からも返答できます。", "지금 응답하려면 Back을 누르세요. 나중에 설정의 초대에서도 응답할 수 있습니다.",
			"按 Back 立即回覆，或稍後在「設定」的「邀請」中回覆。")
		.Add("REFII_MP_REQUEST_ACCEPTED", "Friend request accepted.", "Demande d'ami acceptée.",
			"Freundschaftsanfrage angenommen.", "Richiesta di amicizia accettata.", "Solicitud de amistad aceptada.",
			"Запрос в друзья принят.", "Zaproszenie do znajomych przyjęte.", "Žádost o přátelství přijata.",
			"Barátkérés elfogadva.", "フレンドリクエストを承認しました。", "친구 요청을 수락했습니다.", "已接受好友請求。")
		.Add("REFII_MP_REQUEST_NOT_ACCEPTED", "That friend request could not be accepted.",
			"Cette demande d'ami n'a pas pu être acceptée.", "Diese Freundschaftsanfrage konnte nicht angenommen werden.",
			"Impossibile accettare questa richiesta di amicizia.", "No se pudo aceptar esa solicitud de amistad.",
			"Не удалось принять этот запрос в друзья.", "Nie udało się przyjąć tego zaproszenia do znajomych.",
			"Tuto žádost o přátelství se nepodařilo přijmout.", "Ezt a barátkérést nem sikerült elfogadni.",
			"このフレンドリクエストを承認できませんでした。", "이 친구 요청을 수락할 수 없습니다.", "無法接受這項好友請求。")
		.Add("REFII_MP_REQUEST_DISMISSED", "Friend request dismissed.", "Demande d'ami ignorée.",
			"Freundschaftsanfrage verworfen.", "Richiesta di amicizia ignorata.", "Solicitud de amistad descartada.",
			"Запрос в друзья отклонён.", "Zaproszenie do znajomych odrzucone.", "Žádost o přátelství zamítnuta.",
			"Barátkérés elvetve.", "フレンドリクエストを却下しました。", "친구 요청을 거절했습니다.", "已略過好友請求。")
		.Add("REFII_MP_REQUEST_NOT_DISMISSED", "That friend request could not be dismissed.",
			"Cette demande d'ami n'a pas pu être ignorée.", "Diese Freundschaftsanfrage konnte nicht verworfen werden.",
			"Impossibile ignorare questa richiesta di amicizia.", "No se pudo descartar esa solicitud de amistad.",
			"Не удалось отклонить этот запрос в друзья.", "Nie udało się odrzucić tego zaproszenia do znajomych.",
			"Tuto žádost o přátelství se nepodařilo zamítnout.", "Ezt a barátkérést nem sikerült elvetni.",
			"このフレンドリクエストを却下できませんでした。", "이 친구 요청을 거절할 수 없습니다.", "無法略過這項好友請求。")
		.Add("REFII_MP_INVITE_ACCEPTED", "Invitation accepted.\n\nThe game joins when the host is ready.",
			"Invitation acceptée.\n\nLa partie vous rejoint dès que l'hôte est prêt.",
			"Einladung angenommen.\n\nDas Spiel tritt bei, sobald der Host bereit ist.",
			"Invito accettato.\n\nEntrerai nella partita quando l'ospite sarà pronto.",
			"Invitación aceptada.\n\nTe unirás cuando el anfitrión esté listo.",
			"Приглашение принято.\n\nВы присоединитесь, когда хост будет готов.",
			"Zaproszenie przyjęte.\n\nDołączysz, gdy gospodarz będzie gotowy.",
			"Pozvánka přijata.\n\nPřipojíš se, až bude hostitel připravený.",
			"Meghívó elfogadva.\n\nCsatlakozol, amint a házigazda készen áll.", "招待を承諾しました。\n\nホストの準備ができ次第参加します。",
			"초대를 수락했습니다.\n\n호스트가 준비되면 참가합니다.", "已接受邀請。\n\n主持人準備好後即會加入。")
		.Add("REFII_MP_INVITE_NOT_ACCEPTED", "That invitation could not be accepted.",
			"Cette invitation n'a pas pu être acceptée.", "Diese Einladung konnte nicht angenommen werden.",
			"Impossibile accettare questo invito.", "No se pudo aceptar esa invitación.", "Не удалось принять это приглашение.",
			"Nie udało się przyjąć tego zaproszenia.", "Tuto pozvánku se nepodařilo přijmout.",
			"Ezt a meghívót nem sikerült elfogadni.", "この招待を承諾できませんでした。", "이 초대를 수락할 수 없습니다.", "無法接受這項邀請。")
		.Add("REFII_MP_INVITE_DECLINED", "You declined {0}'s invitation.", "Vous avez refusé l'invitation de {0}.",
			"Du hast die Einladung von {0} abgelehnt.", "Hai rifiutato l'invito di {0}.", "Has rechazado la invitación de {0}.",
			"Вы отклонили приглашение {0}.", "Odrzucono zaproszenie od gracza {0}.", "Odmítl jsi pozvánku od hráče {0}.",
			"Elutasítottad {0} meghívóját.", "{0} からの招待を断りました。", "{0} 님의 초대를 거절했습니다.", "您已拒絕 {0} 的邀請。")
		.Add("REFII_MP_INVITE_GONE", "That invitation is no longer waiting.", "Cette invitation n'est plus en attente.",
			"Diese Einladung wartet nicht mehr.", "Questo invito non è più in attesa.", "Esa invitación ya no está pendiente.",
			"Это приглашение больше не ожидает ответа.", "To zaproszenie już nie czeka na odpowiedź.",
			"Tato pozvánka už nečeká na odpověď.", "Ez a meghívó már nem vár válaszra.", "この招待はもう有効ではありません。",
			"이 초대는 더 이상 대기 중이 아닙니다.", "這項邀請已不再等待回覆。")
		.Add("REFII_MP_ABOUT_INVITE_DENY", "Turns the invitation down. {0} is told.",
			"Refuse l'invitation. {0} en est informé.", "Lehnt die Einladung ab. {0} wird benachrichtigt.",
			"Rifiuta l'invito. {0} viene avvisato.", "Rechaza la invitación. Se avisa a {0}.",
			"Отклонить приглашение. {0} получит уведомление.", "Odrzuca zaproszenie. {0} dostanie powiadomienie.",
			"Odmítne pozvánku. {0} se to dozví.", "Elutasítja a meghívót. {0} értesítést kap.", "招待を断ります。{0} に通知されます。",
			"초대를 거절합니다. {0} 님에게 알려집니다.", "拒絕這項邀請。{0} 會收到通知。")
		.Add("REFII_DISPLAY", "Display", "Affichage", "Anzeige", "Schermo", "Pantalla", "Экран", "Obraz", "Zobrazení",
			"Megjelenítés", "ディスプレイ", "디스플레이", "顯示")
		.Add("REFII_DISPLAY_WINDOW_MODE", "Window Mode", "Mode d'affichage", "Fenstermodus", "Modalità finestra",
			"Modo de ventana", "Режим окна", "Tryb okna", "Režim okna", "Ablakmód", "ウィンドウモード", "창 모드", "視窗模式")
		.Add("REFII_DISPLAY_WINDOWED", "Windowed", "Fenêtré", "Fenster", "Finestra", "Ventana", "В окне", "Okno",
			"V okně", "Ablakos", "ウィンドウ", "창", "視窗")
		.Add("REFII_DISPLAY_BORDERLESS", "Borderless Window", "Fenêtre sans bordure", "Randloses Fenster",
			"Finestra senza bordi", "Ventana sin bordes", "Окно без рамки", "Okno bez ramek", "Okno bez okrajů",
			"Keret nélküli ablak", "ボーダーレスウィンドウ", "테두리 없는 창", "無邊框視窗")
		.Add("REFII_DISPLAY_FULLSCREEN", "Fullscreen", "Plein écran", "Vollbild", "Schermo intero", "Pantalla completa",
			"Полный экран", "Pełny ekran", "Celá obrazovka", "Teljes képernyő", "フルスクリーン", "전체 화면", "全螢幕")
		.Add("REFII_DISPLAY_RESOLUTION", "Resolution", "Résolution", "Auflösung", "Risoluzione", "Resolución",
			"Разрешение", "Rozdzielczość", "Rozlišení", "Felbontás", "解像度", "해상도", "解析度")
		.Add("REFII_DISPLAY_MATCH_WINDOW", "Match Window", "Taille de la fenêtre", "Fenstergröße", "Come la finestra",
			"Igual que la ventana", "По размеру окна", "Dopasuj do okna", "Podle okna", "Ablakhoz igazítva",
			"ウィンドウに合わせる", "창에 맞춤", "符合視窗")
		.Add("REFII_DISPLAY_VSYNC", "Vertical Sync", "Synchronisation verticale", "Vertikale Synchronisation",
			"Sincronizzazione verticale", "Sincronización vertical", "Вертикальная синхронизация",
			"Synchronizacja pionowa", "Vertikální synchronizace", "Függőleges szinkron", "垂直同期", "수직 동기화", "垂直同步")
		.Add("REFII_DISPLAY_VSYNC_MAILBOX", "Mailbox", "Mailbox", "Mailbox", "Mailbox", "Mailbox", "Mailbox", "Mailbox",
			"Mailbox", "Mailbox", "メールボックス", "메일박스", "信箱")
		.Add("REFII_DISPLAY_VSYNC_ADAPTIVE", "Adaptive", "Adaptative", "Adaptiv", "Adattiva", "Adaptativa", "Адаптивная",
			"Adaptacyjna", "Adaptivní", "Adaptív", "アダプティブ", "적응형", "自適應")
		.Add("REFII_DISPLAY_ON", "On", "Activé", "Ein", "Attivo", "Activado", "Вкл.", "Wł.", "Zapnuto", "Be", "オン", "켜기",
			"開啟")
		.Add("REFII_DISPLAY_OFF", "Off", "Désactivé", "Aus", "Disattivo", "Desactivado", "Выкл.", "Wył.", "Vypnuto", "Ki",
			"オフ", "끄기", "關閉")
		.Add("REFII_DISPLAY_FRAME_LIMIT", "Frame Rate Limit", "Limite d'images par seconde", "Bildratenbegrenzung",
			"Limite fotogrammi", "Límite de fotogramas", "Ограничение частоты кадров", "Limit klatek",
			"Omezení snímkové frekvence", "Képkockasebesség-korlát", "フレームレート上限", "프레임 속도 제한", "影格率上限")
		.Add("REFII_DISPLAY_UNCAPPED", "Uncapped", "Illimité", "Unbegrenzt", "Illimitato", "Sin límite", "Без ограничения",
			"Bez limitu", "Neomezeno", "Korlátlan", "上限なし", "제한 없음", "無上限")
		.Add("REFII_DISPLAY_FOV", "Field of View", "Champ de vision", "Sichtfeld", "Campo visivo", "Campo de visión",
			"Поле зрения", "Pole widzenia", "Zorné pole", "Látómező", "視野角", "시야각", "視野")
		.Add("REFII_DISPLAY_FOV_DEFAULT", "Default", "Par défaut", "Standard", "Predefinito", "Predeterminado",
			"По умолчанию", "Domyślne", "Výchozí", "Alapértelmezett", "デフォルト", "기본값", "預設")
		// The Controls page, both titles (Engine_UiControlsPage): its title, rows, captions and headings.
		.Add("REFII_CONTROLS_TITLE", "Controller and Keyboard", "Manette et clavier", "Controller und Tastatur",
			"Controller e tastiera", "Mando y teclado", "Контроллер и клавиатура", "Kontroler i klawiatura",
			"Ovladač a klávesnice", "Kontroller és billentyűzet", "コントローラーとキーボード", "컨트롤러 및 키보드", "控制器與鍵盤")
		.Add("REFII_CONTROLS_RESET_CAPTION", "Reset ({0} saves, B keeps)", "Réinitialiser ({0} enregistre, B conserve)",
			"Zurücksetzen ({0} speichert, B behält)", "Ripristina ({0} salva, B mantiene)",
			"Restablecer ({0} guarda, B conserva)", "Сброс ({0} — сохранить, B — оставить)",
			"Resetuj ({0} zapisuje, B zachowuje)", "Obnovit ({0} uloží, B ponechá)", "Visszaállítás ({0}: mentés, B: megtartás)",
			"リセット ({0} で保存、B で維持)", "초기화 ({0} 저장, B 유지)", "重設 ({0} 儲存，B 保留)")
		.Add("REFII_CONTROLS_PRESS_BUTTON", "Press a button...", "Appuyez sur un bouton...", "Controllertaste drücken...",
			"Premi un pulsante...", "Pulsa un botón...", "Нажмите кнопку...", "Naciśnij przycisk...", "Stiskni tlačítko...",
			"Nyomj meg egy gombot...", "ボタンを押してください...", "버튼을 누르십시오...", "請按下按鈕...")
		.Add("REFII_CONTROLS_PRESS_KEY", "Press a key...", "Appuyez sur une touche...", "Tastaturtaste drücken...",
			"Premi un tasto...", "Pulsa una tecla...", "Нажмите клавишу...", "Naciśnij klawisz...", "Stiskni klávesu...",
			"Nyomj meg egy billentyűt...", "キーを押してください...", "키를 누르십시오...", "請按下按鍵...")
		.Add("REFII_CONTROLS_PRESS_CHORD", "Press a button, or hold several...",
			"Appuyez sur un bouton, ou maintenez-en plusieurs...", "Controllertaste drücken oder mehrere halten...",
			"Premi un pulsante o tienine premuti diversi...", "Pulsa un botón o mantén varios...",
			"Нажмите кнопку или удерживайте несколько...", "Naciśnij przycisk lub przytrzymaj kilka...",
			"Stiskni tlačítko, nebo jich podrž několik...", "Nyomj meg egy gombot, vagy tarts lenyomva többet...",
			"ボタンを押すか、複数を長押ししてください...", "버튼을 누르거나 여러 개를 누르고 계십시오...",
			"請按下按鈕，或同時按住數個...")
		.Add("REFII_CONTROLS_PRESS_KEY_ESC", "Press a key... (Esc cancels)", "Appuyez sur une touche... (Échap pour annuler)",
			"Tastaturtaste drücken... (Esc bricht ab)", "Premi un tasto... (Esc annulla)", "Pulsa una tecla... (Esc cancela)",
			"Нажмите клавишу... (Esc — отмена)", "Naciśnij klawisz... (Esc anuluje)", "Stiskni klávesu... (Esc zruší)",
			"Nyomj meg egy billentyűt... (Esc: mégse)", "キーを押してください... (Esc でキャンセル)",
			"키를 누르십시오... (Esc 취소)", "請按下按鍵... (Esc 取消)")
		.Add("REFII_CONTROLS_PRESS_BUTTON_ESC", "Press a button... (Esc cancels)",
			"Appuyez sur un bouton... (Échap pour annuler)", "Controllertaste drücken... (Esc bricht ab)",
			"Premi un pulsante... (Esc annulla)", "Pulsa un botón... (Esc cancela)", "Нажмите кнопку... (Esc — отмена)",
			"Naciśnij przycisk... (Esc anuluje)", "Stiskni tlačítko... (Esc zruší)", "Nyomj meg egy gombot... (Esc: mégse)",
			"ボタンを押してください... (Esc でキャンセル)", "버튼을 누르십시오... (Esc 취소)", "請按下按鈕... (Esc 取消)")
		.Add("REFII_CONTROLS_DEFAULT_OF", "Default ({0})", "Par défaut ({0})", "Standard ({0})", "Predefinito ({0})",
			"Predeterminado ({0})", "По умолчанию ({0})", "Domyślne ({0})", "Výchozí ({0})", "Alapértelmezés ({0})",
			"初期設定 ({0})", "기본값 ({0})", "預設 ({0})")
		.Add("REFII_CONTROLS_UNBOUND", "Unbound", "Non assigné", "Nicht belegt", "Non assegnato", "Sin asignar",
			"Не назначено", "Nieprzypisane", "Nepřiřazeno", "Nincs hozzárendelve", "未割り当て", "할당 안 됨", "未指定")
		.Add("REFII_CONTROLS_CONTROLLER_ROW", "{0} (controller)", "{0} (manette)", "{0} (Controller)", "{0} (controller)",
			"{0} (mando)", "{0} (контроллер)", "{0} (kontroler)", "{0} (ovladač)", "{0} (kontroller)", "{0} (コントローラー)",
			"{0} (컨트롤러)", "{0} (控制器)")
		.Add("REFII_CONTROLS_ALSO", "  (also {0})", "  (aussi {0})", "  (auch {0})", "  (anche {0})", "  (también {0})",
			"  (также {0})", "  (także {0})", "  (také {0})", "  (még: {0})", "  (他: {0})", "  (또한 {0})", "  (亦為 {0})")
		.Add("REFII_CONTROLS_RESET_ALL", "Reset everything", "Tout réinitialiser", "Alles zurücksetzen", "Ripristina tutto",
			"Restablecer todo", "Сбросить всё", "Resetuj wszystko", "Obnovit vše", "Minden visszaállítása", "すべてリセット",
			"모두 초기화", "全部重設")
		.Add("REFII_CONTROLS_CONTROLLER", "Controller", "Manette", "Controller", "Controller", "Mando", "Контроллер",
			"Kontroler", "Ovladač", "Kontroller", "コントローラー", "컨트롤러", "控制器")
		.Add("REFII_CONTROLS_BUTTON_PROMPTS", "Button prompts", "Icônes des boutons", "Tastensymbole", "Icone dei pulsanti",
			"Iconos de botones", "Значки кнопок", "Ikony przycisków", "Ikony tlačítek", "Gombikonok", "ボタン表示", "버튼 표시",
			"按鈕提示")
		.Add("REFII_CONTROLS_PROMPTS_AUTO", "Automatic (follow the controller)", "Automatique (selon la manette)",
			"Automatisch (wie der Controller)", "Automatico (segue il controller)", "Automático (según el mando)",
			"Автоматически (по контроллеру)", "Automatycznie (według kontrolera)", "Automaticky (podle ovladače)",
			"Automatikus (a kontroller szerint)", "自動 (コントローラーに合わせる)", "자동 (컨트롤러에 맞춤)", "自動 (依控制器)")
		.Add("REFII_CONTROLS_GLYPH_PACK", "Glyph pack", "Pack d'icônes", "Symbolpaket", "Pacchetto icone",
			"Paquete de iconos", "Набор значков", "Pakiet ikon", "Sada ikon", "Ikoncsomag", "アイコンパック", "아이콘 팩", "圖示套件")
		.Add("REFII_CONTROLS_BUILT_IN", "Built-in", "Intégré", "Integriert", "Integrato", "Integrado", "Встроенный",
			"Wbudowany", "Vestavěná", "Beépített", "内蔵", "기본 제공", "內建")
		.Add("REFII_CONTROLS_PAD_BUTTONS", "Controller buttons", "Boutons de la manette", "Controllertasten",
			"Pulsanti del controller", "Botones del mando", "Кнопки контроллера", "Przyciski kontrolera", "Tlačítka ovladače",
			"Kontrollergombok", "コントローラーのボタン", "컨트롤러 버튼", "控制器按鈕")
		.Add("REFII_CONTROLS_PLAYER_PAD_BUTTONS", "Player {0} controller buttons", "Boutons de la manette du joueur {0}",
			"Controllertasten von Spieler {0}", "Pulsanti del controller del giocatore {0}", "Botones del mando del jugador {0}",
			"Кнопки контроллера игрока {0}", "Przyciski kontrolera gracza {0}", "Tlačítka ovladače hráče {0}",
			"{0}. játékos kontrollergombjai", "プレイヤー {0} のコントローラーのボタン", "플레이어 {0} 컨트롤러 버튼",
			"玩家 {0} 控制器按鈕")
		.Add("REFII_CONTROLS_RESET_PAD", "Reset controller buttons", "Réinitialiser les boutons de la manette",
			"Controllertasten zurücksetzen", "Ripristina i pulsanti del controller", "Restablecer los botones del mando",
			"Сбросить кнопки контроллера", "Resetuj przyciski kontrolera", "Obnovit tlačítka ovladače",
			"Kontrollergombok visszaállítása", "コントローラーのボタンをリセット", "컨트롤러 버튼 초기화", "重設控制器按鈕")
		.Add("REFII_CONTROLS_MOUSE", "Mouse", "Souris", "Maus", "Mouse", "Ratón", "Мышь", "Mysz", "Myš", "Egér", "マウス",
			"마우스", "滑鼠")
		.Add("REFII_CONTROLS_MOUSE_SENSITIVITY", "Mouse sensitivity", "Sensibilité de la souris", "Mausempfindlichkeit",
			"Sensibilità del mouse", "Sensibilidad del ratón", "Чувствительность мыши", "Czułość myszy", "Citlivost myši",
			"Egérérzékenység", "マウス感度", "마우스 감도", "滑鼠靈敏度")
		.Add("REFII_CONTROLS_DEFAULT_VALUE", "{0} (default)", "{0} (par défaut)", "{0} (Standard)", "{0} (predefinito)",
			"{0} (predeterminado)", "{0} (по умолчанию)", "{0} (domyślnie)", "{0} (výchozí)", "{0} (alapértelmezés)",
			"{0} (初期設定)", "{0} (기본값)", "{0} (預設)")
		.Add("REFII_CONTROLS_INVERT_X", "Invert camera left and right", "Inverser la caméra gauche-droite",
			"Kamera links/rechts umkehren", "Inverti telecamera sinistra/destra", "Invertir cámara izquierda/derecha",
			"Инвертировать камеру по горизонтали", "Odwróć kamerę w poziomie", "Obrátit kameru vlevo a vpravo",
			"Kamera bal-jobb invertálása", "カメラの左右反転", "카메라 좌우 반전", "鏡頭左右反轉")
		.Add("REFII_CONTROLS_MOUSE_LOCK", "Keep the cursor in the window in play", "Garder le curseur dans la fenêtre en jeu",
			"Mauszeiger im Spiel im Fenster halten", "Tieni il cursore nella finestra durante il gioco",
			"Mantener el cursor en la ventana al jugar", "Удерживать курсор в окне во время игры",
			"Trzymaj kursor w oknie podczas gry", "Při hraní drž kurzor v okně", "Játék közben a kurzor az ablakban marad",
			"プレイ中はカーソルをウィンドウ内に固定", "플레이 중 커서를 창 안에 고정", "遊戲時將游標鎖定在視窗內")
		.Add("REFII_CONTROLS_KEYBOARD_MOUSE", "Keyboard and mouse", "Clavier et souris", "Tastatur und Maus",
			"Tastiera e mouse", "Teclado y ratón", "Клавиатура и мышь", "Klawiatura i mysz", "Klávesnice a myš",
			"Billentyűzet és egér", "キーボードとマウス", "키보드 및 마우스", "鍵盤與滑鼠")
		.Add("REFII_CONTROLS_RESET_KEYS", "Reset keyboard and mouse", "Réinitialiser clavier et souris",
			"Tastatur und Maus zurücksetzen", "Ripristina tastiera e mouse", "Restablecer teclado y ratón",
			"Сбросить клавиатуру и мышь", "Resetuj klawiaturę i mysz", "Obnovit klávesnici a myš",
			"Billentyűzet és egér visszaállítása", "キーボードとマウスをリセット", "키보드 및 마우스 초기화", "重設鍵盤與滑鼠")
		.Add("REFII_CONTROLS_RESET_MOD", "Reset {0}", "Réinitialiser {0}", "{0} zurücksetzen", "Ripristina {0}",
			"Restablecer {0}", "Сбросить: {0}", "Resetuj: {0}", "Obnovit: {0}", "{0} visszaállítása", "{0} をリセット",
			"{0} 초기화", "重設 {0}")
		// Each key action's row (KeyLine.ActionLabel: REFII_CONTROLS_KEY_ + the action id upper-cased). The English is
		// the label the id spelled before; Fable 2's table (GameInput.DefaultKeyActions) then Fable 3's extras
		// (Fable3Input.Actions). An action no row names still reads its id spaced.
		.Add("REFII_CONTROLS_KEY_MOVE_FORWARD", "Move forward", "Avancer", "Vorwärts", "Avanti", "Avanzar", "Вперёд",
			"Do przodu", "Dopředu", "Előre", "前進", "앞으로 이동", "向前移動")
		.Add("REFII_CONTROLS_KEY_MOVE_BACK", "Move back", "Reculer", "Rückwärts", "Indietro", "Retroceder", "Назад",
			"Do tyłu", "Dozadu", "Hátra", "後退", "뒤로 이동", "向後移動")
		.Add("REFII_CONTROLS_KEY_MOVE_LEFT", "Move left", "Aller à gauche", "Nach links", "Sinistra", "Izquierda", "Влево",
			"W lewo", "Doleva", "Balra", "左へ移動", "왼쪽으로 이동", "向左移動")
		.Add("REFII_CONTROLS_KEY_MOVE_RIGHT", "Move right", "Aller à droite", "Nach rechts", "Destra", "Derecha", "Вправо",
			"W prawo", "Doprava", "Jobbra", "右へ移動", "오른쪽으로 이동", "向右移動")
		.Add("REFII_CONTROLS_KEY_WALK", "Walk", "Marcher", "Gehen", "Cammina", "Caminar", "Шаг", "Chód", "Chůze", "Séta",
			"歩く", "걷기", "行走")
		.Add("REFII_CONTROLS_KEY_SPRINT", "Sprint", "Courir", "Sprinten", "Corri", "Correr", "Бег", "Bieg", "Běh", "Futás",
			"ダッシュ", "달리기", "奔跑")
		.Add("REFII_CONTROLS_KEY_INTERACT", "Interact", "Interagir", "Interagieren", "Interagisci", "Interactuar",
			"Взаимодействие", "Interakcja", "Interakce", "Interakció", "インタラクト", "상호작용", "互動")
		.Add("REFII_CONTROLS_KEY_ATTACK", "Attack", "Attaquer", "Angreifen", "Attacca", "Atacar", "Атака", "Atak", "Útok",
			"Támadás", "攻撃", "공격", "攻擊")
		.Add("REFII_CONTROLS_KEY_MELEE_MODE", "Melee mode", "Mode corps à corps", "Nahkampfmodus", "Modalità corpo a corpo",
			"Modo cuerpo a cuerpo", "Режим ближнего боя", "Tryb walki wręcz", "Režim boje zblízka", "Közelharci mód",
			"近接モード", "근접 모드", "近戰模式")
		.Add("REFII_CONTROLS_KEY_RANGED_MODE", "Ranged mode", "Mode à distance", "Fernkampfmodus", "Modalità a distanza",
			"Modo a distancia", "Режим дальнего боя", "Tryb walki dystansowej", "Režim boje na dálku", "Távolsági mód",
			"遠距離モード", "원거리 모드", "遠程模式")
		.Add("REFII_CONTROLS_KEY_MAGIC_MODE", "Magic mode", "Mode magie", "Magiemodus", "Modalità magia", "Modo magia",
			"Режим магии", "Tryb magii", "Režim magie", "Mágia mód", "魔法モード", "마법 모드", "魔法模式")
		.Add("REFII_CONTROLS_KEY_MELEE", "Melee", "Corps à corps", "Nahkampf", "Corpo a corpo", "Cuerpo a cuerpo",
			"Ближний бой", "Walka wręcz", "Boj zblízka", "Közelharc", "近接攻撃", "근접 공격", "近戰")
		.Add("REFII_CONTROLS_KEY_RANGED", "Ranged", "Attaque à distance", "Fernkampf", "Attacco a distanza", "A distancia",
			"Дальний бой", "Walka dystansowa", "Boj na dálku", "Távolsági harc", "遠距離攻撃", "원거리 공격", "遠程")
		.Add("REFII_CONTROLS_KEY_MAGIC", "Magic", "Magie", "Magie", "Magia", "Magia", "Магия", "Magia", "Magie", "Mágia",
			"魔法", "마법", "魔法")
		.Add("REFII_CONTROLS_KEY_TARGET_LOCK", "Target lock", "Verrouillage de cible", "Zielerfassung", "Blocco bersaglio",
			"Fijar objetivo", "Захват цели", "Namierzanie celu", "Zaměření cíle", "Célzárolás", "ターゲットロック", "목표 고정",
			"鎖定目標")
		.Add("REFII_CONTROLS_KEY_FIRST_PERSON", "First person", "Vue à la première personne", "Ego-Perspektive",
			"Prima persona", "Primera persona", "Вид от первого лица", "Widok z pierwszej osoby", "Pohled z první osoby",
			"Belső nézet", "一人称視点", "1인칭 시점", "第一人稱視角")
		.Add("REFII_CONTROLS_KEY_SPELLS_MENU", "Spells menu", "Menu des sorts", "Zaubermenü", "Menu incantesimi",
			"Menú de hechizos", "Меню заклинаний", "Menu czarów", "Nabídka kouzel", "Varázslatmenü", "呪文メニュー", "주문 메뉴",
			"法術選單")
		.Add("REFII_CONTROLS_KEY_EXPRESSION_WHEEL", "Expression wheel", "Roue des expressions", "Ausdrucksrad",
			"Ruota delle espressioni", "Rueda de expresiones", "Колесо выражений", "Koło ekspresji", "Kolo výrazů",
			"Kifejezéskerék", "表現ホイール", "표현 휠", "表情輪盤")
		.Add("REFII_CONTROLS_KEY_CAMERA_MODE", "Camera mode", "Mode caméra", "Kameramodus", "Modalità telecamera",
			"Modo de cámara", "Режим камеры", "Tryb kamery", "Režim kamery", "Kameramód", "カメラモード", "카메라 모드",
			"攝影機模式")
		.Add("REFII_CONTROLS_KEY_PHOTO_MODE", "Photo mode", "Mode photo", "Fotomodus", "Modalità foto", "Modo foto",
			"Фоторежим", "Tryb fotograficzny", "Fotorežim", "Fotómód", "フォトモード", "사진 모드", "拍照模式")
		.Add("REFII_CONTROLS_KEY_GO_TO_PARTNER", "Go to partner", "Rejoindre le partenaire", "Zum Partner",
			"Raggiungi il compagno", "Ir con el compañero", "К напарнику", "Do partnera", "K partnerovi", "A társhoz",
			"パートナーのもとへ", "파트너에게 이동", "前往夥伴身邊")
		.Add("REFII_CONTROLS_KEY_PAUSE", "Pause", "Pause", "Pause", "Pausa", "Pausa", "Пауза", "Pauza", "Pauza", "Szünet",
			"ポーズ", "일시 정지", "暫停")
		.Add("REFII_CONTROLS_KEY_BACK", "Back", "Retour", "Zurück", "Indietro", "Atrás", "Назад", "Wstecz", "Zpět", "Vissza",
			"戻る", "뒤로", "返回")
		.Add("REFII_CONTROLS_KEY_ITEM_UP", "Item up", "Objet : haut", "Gegenstand oben", "Oggetto su", "Objeto arriba",
			"Предмет вверх", "Przedmiot w górę", "Předmět nahoru", "Tárgy fel", "アイテム上", "아이템 위", "物品上")
		.Add("REFII_CONTROLS_KEY_ITEM_DOWN", "Item down", "Objet : bas", "Gegenstand unten", "Oggetto giù", "Objeto abajo",
			"Предмет вниз", "Przedmiot w dół", "Předmět dolů", "Tárgy le", "アイテム下", "아이템 아래", "物品下")
		.Add("REFII_CONTROLS_KEY_ITEM_LEFT", "Item left", "Objet : gauche", "Gegenstand links", "Oggetto sinistra",
			"Objeto izquierda", "Предмет влево", "Przedmiot w lewo", "Předmět doleva", "Tárgy balra", "アイテム左",
			"아이템 왼쪽", "物品左")
		.Add("REFII_CONTROLS_KEY_ITEM_RIGHT", "Item right", "Objet : droite", "Gegenstand rechts", "Oggetto destra",
			"Objeto derecha", "Предмет вправо", "Przedmiot w prawo", "Předmět doprava", "Tárgy jobbra", "アイテム右",
			"아이템 오른쪽", "物品右")
		.Add("REFII_CONTROLS_KEY_TAB_PREV", "Tab prev", "Onglet précédent", "Vorheriger Reiter", "Scheda precedente",
			"Pestaña anterior", "Предыдущая вкладка", "Poprzednia karta", "Předchozí karta", "Előző lap", "前のタブ", "이전 탭",
			"上一個分頁")
		.Add("REFII_CONTROLS_KEY_TAB_NEXT", "Tab next", "Onglet suivant", "Nächster Reiter", "Scheda successiva",
			"Pestaña siguiente", "Следующая вкладка", "Następna karta", "Další karta", "Következő lap", "次のタブ", "다음 탭",
			"下一個分頁")
		.Add("REFII_CONTROLS_KEY_ROLL", "Roll", "Roulade", "Rolle", "Capriola", "Voltereta", "Кувырок", "Przewrót",
			"Kotoul", "Gurulás", "ローリング", "구르기", "翻滾")
		.Add("REFII_CONTROLS_KEY_LOOK_AT", "Look at", "Regarder", "Ansehen", "Guarda", "Mirar", "Осмотреться", "Spójrz",
			"Podívat se", "Odanézés", "注目", "바라보기", "注視")
		.Add("REFII_CONTROLS_KEY_QUICK_MENU", "Quick menu", "Menu rapide", "Schnellmenü", "Menu rapido", "Menú rápido",
			"Быстрое меню", "Szybkie menu", "Rychlá nabídka", "Gyorsmenü", "クイックメニュー", "빠른 메뉴", "快速選單")
		.Add("REFII_CONTROLS_KEY_NICKNAME", "Nickname", "Surnom", "Spitzname", "Soprannome", "Apodo", "Прозвище",
			"Przydomek", "Přezdívka", "Becenév", "ニックネーム", "별명", "綽號")
		.Add("REFII_CONTROLS_KEY_QUICK_SAVE", "Quick save", "Sauvegarde rapide", "Schnellspeichern", "Salvataggio rapido",
			"Guardado rápido", "Быстрое сохранение", "Szybki zapis", "Rychlé uložení", "Gyorsmentés", "クイックセーブ",
			"빠른 저장", "快速儲存")
		.Add("REFII_CONTROLS_KEY_SAFETY_MODE", "Safety mode", "Mode sécurité", "Sicherheitsmodus", "Modalità sicura",
			"Modo seguro", "Безопасный режим", "Tryb bezpieczny", "Bezpečný režim", "Biztonsági mód", "セーフティモード",
			"안전 모드", "安全模式")
		.Add("REFII_CONTROLS_KEY_LITE_PAUSE", "Lite pause", "Pause légère", "Leichte Pause", "Pausa leggera", "Pausa ligera",
			"Лёгкая пауза", "Lekka pauza", "Lehká pauza", "Könnyű szünet", "簡易ポーズ", "간이 일시 정지", "簡易暫停")
		.Add("REFII_CONTROLS_KEY_SHORTCUT_UP", "Shortcut up", "Raccourci haut", "Schnellzugriff oben", "Scorciatoia su",
			"Atajo arriba", "Ярлык вверх", "Skrót w górę", "Zkratka nahoru", "Gyorsgomb fel", "ショートカット上", "단축키 위",
			"快捷鍵上")
		.Add("REFII_CONTROLS_KEY_SHORTCUT_LEFT", "Shortcut left", "Raccourci gauche", "Schnellzugriff links",
			"Scorciatoia sinistra", "Atajo izquierda", "Ярлык влево", "Skrót w lewo", "Zkratka doleva", "Gyorsgomb balra",
			"ショートカット左", "단축키 왼쪽", "快捷鍵左")
		.Add("REFII_CONTROLS_KEY_SHORTCUT_DOWN", "Shortcut down", "Raccourci bas", "Schnellzugriff unten", "Scorciatoia giù",
			"Atajo abajo", "Ярлык вниз", "Skrót w dół", "Zkratka dolů", "Gyorsgomb le", "ショートカット下", "단축키 아래",
			"快捷鍵下")
		.Add("REFII_CONTROLS_KEY_SHORTCUT_RIGHT", "Shortcut right", "Raccourci droite", "Schnellzugriff rechts",
			"Scorciatoia destra", "Atajo derecha", "Ярлык вправо", "Skrót w prawo", "Zkratka doprava", "Gyorsgomb jobbra",
			"ショートカット右", "단축키 오른쪽", "快捷鍵右")
		.Add("REFII_CONTROLS_KEY_PRESS_START", "Press start", "Appuyer sur START", "START drücken", "Premi START",
			"Pulsar START", "Нажать START", "Naciśnij START", "Stisknout START", "START megnyomása", "START を押す",
			"START 누르기", "按下 START")
		.Add("REFII_CONTROLS_KEY_MENU_ACCEPT", "Menu accept", "Valider (menu)", "Bestätigen (Menü)", "Conferma (menu)",
			"Aceptar (menú)", "Подтвердить (меню)", "Zatwierdź (menu)", "Potvrdit (nabídka)", "Elfogadás (menü)",
			"決定 (メニュー)", "확인 (메뉴)", "確認 (選單)")
		.Add("REFII_CONTROLS_KEY_MENU_X", "Menu x", "X (menu)", "X (Menü)", "X (menu)", "X (menú)", "X (меню)", "X (menu)",
			"X (nabídka)", "X (menü)", "X (メニュー)", "X (메뉴)", "X (選單)")
		.Add("REFII_CONTROLS_KEY_MENU_Y", "Menu y", "Y (menu)", "Y (Menü)", "Y (menu)", "Y (menú)", "Y (меню)", "Y (menu)",
			"Y (nabídka)", "Y (menü)", "Y (メニュー)", "Y (메뉴)", "Y (選單)")
		.Add("REFII_CONTROLS_KEY_MENU_UP", "Menu up", "Haut (menu)", "Oben (Menü)", "Su (menu)", "Arriba (menú)",
			"Вверх (меню)", "W górę (menu)", "Nahoru (nabídka)", "Fel (menü)", "上 (メニュー)", "위 (메뉴)", "上 (選單)")
		.Add("REFII_CONTROLS_KEY_MENU_DOWN", "Menu down", "Bas (menu)", "Unten (Menü)", "Giù (menu)", "Abajo (menú)",
			"Вниз (меню)", "W dół (menu)", "Dolů (nabídka)", "Le (menü)", "下 (メニュー)", "아래 (메뉴)", "下 (選單)")
		.Add("REFII_CONTROLS_KEY_MENU_LEFT", "Menu left", "Gauche (menu)", "Links (Menü)", "Sinistra (menu)",
			"Izquierda (menú)", "Влево (меню)", "W lewo (menu)", "Doleva (nabídka)", "Balra (menü)", "左 (メニュー)",
			"왼쪽 (메뉴)", "左 (選單)")
		.Add("REFII_CONTROLS_KEY_MENU_RIGHT", "Menu right", "Droite (menu)", "Rechts (Menü)", "Destra (menu)",
			"Derecha (menú)", "Вправо (меню)", "W prawo (menu)", "Doprava (nabídka)", "Jobbra (menü)", "右 (メニュー)",
			"오른쪽 (메뉴)", "右 (選單)")
		.Add("REFII_CONTROLS_KEY_SCROLL_PREV", "Scroll prev", "Défiler en arrière", "Zurückblättern", "Scorri indietro",
			"Desplazar atrás", "Прокрутка назад", "Przewiń wstecz", "Posunout zpět", "Görgetés vissza", "前へスクロール",
			"이전으로 스크롤", "向前捲動")
		.Add("REFII_CONTROLS_KEY_SCROLL_NEXT", "Scroll next", "Défiler en avant", "Weiterblättern", "Scorri avanti",
			"Desplazar adelante", "Прокрутка вперёд", "Przewiń dalej", "Posunout dál", "Görgetés előre", "次へスクロール",
			"다음으로 스크롤", "向後捲動")
		.Add("REFII_CONTROLS_KEY_MAP_ACCEPT", "Map accept", "Valider (carte)", "Bestätigen (Karte)", "Conferma (mappa)",
			"Aceptar (mapa)", "Подтвердить (карта)", "Zatwierdź (mapa)", "Potvrdit (mapa)", "Elfogadás (térkép)",
			"決定 (マップ)", "확인 (지도)", "確認 (地圖)")
		.Add("REFII_CONTROLS_KEY_MAP_CANCEL", "Map cancel", "Annuler (carte)", "Abbrechen (Karte)", "Annulla (mappa)",
			"Cancelar (mapa)", "Отмена (карта)", "Anuluj (mapa)", "Zrušit (mapa)", "Mégse (térkép)", "キャンセル (マップ)",
			"취소 (지도)", "取消 (地圖)")
		.Add("REFII_CONTROLS_KEY_MAP_ACTION_1", "Map action 1", "Action 1 (carte)", "Aktion 1 (Karte)", "Azione 1 (mappa)",
			"Acción 1 (mapa)", "Действие 1 (карта)", "Akcja 1 (mapa)", "Akce 1 (mapa)", "1. művelet (térkép)",
			"アクション 1 (マップ)", "동작 1 (지도)", "動作 1 (地圖)")
		.Add("REFII_CONTROLS_KEY_MAP_ACTION_2", "Map action 2", "Action 2 (carte)", "Aktion 2 (Karte)", "Azione 2 (mappa)",
			"Acción 2 (mapa)", "Действие 2 (карта)", "Akcja 2 (mapa)", "Akce 2 (mapa)", "2. művelet (térkép)",
			"アクション 2 (マップ)", "동작 2 (지도)", "動作 2 (地圖)")
		.Add("REFII_CONTROLS_KEY_MAP_MOVE_ITEM", "Map move item", "Déplacer un objet (carte)",
			"Gegenstand verschieben (Karte)", "Sposta oggetto (mappa)", "Mover objeto (mapa)", "Переместить предмет (карта)",
			"Przesuń przedmiot (mapa)", "Přesunout předmět (mapa)", "Tárgy mozgatása (térkép)", "アイテム移動 (マップ)",
			"아이템 이동 (지도)", "移動物品 (地圖)")
		.Add("REFII_CONTROLS_KEY_MAP_ORBIT_CLOCKWISE", "Map orbit clockwise", "Tourner la carte (sens horaire)",
			"Karte im Uhrzeigersinn drehen", "Ruota la mappa in senso orario", "Girar el mapa en sentido horario",
			"Вращать карту по часовой стрелке", "Obróć mapę zgodnie z ruchem wskazówek zegara",
			"Otočit mapu po směru hodinových ručiček", "Térkép forgatása az óramutató irányába", "マップを右回りに回転",
			"지도 시계 방향 회전", "順時針旋轉地圖")
		.Add("REFII_CONTROLS_KEY_MAP_ORBIT_ANTICLOCKWISE", "Map orbit anticlockwise", "Tourner la carte (sens antihoraire)",
			"Karte gegen den Uhrzeigersinn drehen", "Ruota la mappa in senso antiorario", "Girar el mapa en sentido antihorario",
			"Вращать карту против часовой стрелки", "Obróć mapę przeciwnie do ruchu wskazówek zegara",
			"Otočit mapu proti směru hodinových ručiček", "Térkép forgatása az óramutatóval szemben", "マップを左回りに回転",
			"지도 반시계 방향 회전", "逆時針旋轉地圖")
		.Add("REFII_CONTROLS_KEY_CHOICE_1", "Choice 1", "Choix 1", "Auswahl 1", "Scelta 1", "Opción 1", "Выбор 1", "Wybór 1",
			"Volba 1", "1. választás", "選択肢 1", "선택 1", "選項 1")
		.Add("REFII_CONTROLS_KEY_CHOICE_2", "Choice 2", "Choix 2", "Auswahl 2", "Scelta 2", "Opción 2", "Выбор 2", "Wybór 2",
			"Volba 2", "2. választás", "選択肢 2", "선택 2", "選項 2")
		.Add("REFII_CONTROLS_KEY_CHOICE_3", "Choice 3", "Choix 3", "Auswahl 3", "Scelta 3", "Opción 3", "Выбор 3", "Wybór 3",
			"Volba 3", "3. választás", "選択肢 3", "선택 3", "選項 3")
		.Add("REFII_CONTROLS_KEY_CHOICE_4", "Choice 4", "Choix 4", "Auswahl 4", "Scelta 4", "Opción 4", "Выбор 4", "Wybór 4",
			"Volba 4", "4. választás", "選択肢 4", "선택 4", "選項 4")
		.Add("REFII_CONTROLS_KEY_CHOICE_5", "Choice 5", "Choix 5", "Auswahl 5", "Scelta 5", "Opción 5", "Выбор 5", "Wybór 5",
			"Volba 5", "5. választás", "選択肢 5", "선택 5", "選項 5")
		// A mod's menu box paged past its rows (Engine_UiModMenuBox).
		.Add("REFII_MODBOX_NEXT_PAGE", "Next page", "Page suivante", "Nächste Seite", "Pagina successiva", "Página siguiente",
			"Следующая страница", "Następna strona", "Další strana", "Következő oldal", "次のページ", "다음 페이지", "下一頁")
		.Add("REFII_MODBOX_PREVIOUS_PAGE", "Previous page", "Page précédente", "Vorherige Seite", "Pagina precedente",
			"Página anterior", "Предыдущая страница", "Poprzednia strona", "Předchozí strana", "Előző oldal", "前のページ",
			"이전 페이지", "上一頁")
		// The joiner's mod-sync consent box and its progress line (Engine_ModSync). The box's A caption is the
		// game's GUI_DIALOG_ACCEPT; its B caption, which the book has no word for, is REFII_MODSYNC_DECLINE.
		.Add("REFII_MODSYNC_DECLINE", "Decline", "Refuser", "Ablehnen", "Rifiuta", "Rechazar", "Отказаться", "Odrzuć",
			"Odmítnout", "Elutasítás", "拒否", "거절", "拒絕")
		.Add("REFII_MODSYNC_NONE_NAMED", "{0} runs no mods. To play together, your mods are suspended for this session.",
			"{0} n'utilise aucun mod. Pour jouer ensemble, vos mods sont suspendus pour cette session.",
			"{0} verwendet keine Mods. Damit ihr zusammen spielen könnt, sind deine Mods für diese Sitzung ausgesetzt.",
			"{0} non usa mod. Per giocare insieme, le tue mod sono sospese per questa sessione.",
			"{0} no usa mods. Para jugar juntos, tus mods se suspenden durante esta sesión.",
			"{0} не использует моды. Чтобы играть вместе, ваши моды приостановлены на эту сессию.",
			"{0} nie używa modów. Aby grać razem, twoje mody są zawieszone na tę sesję.",
			"{0} nepoužívá žádné módy. Abyste mohli hrát spolu, tvoje módy jsou pro tuto relaci pozastaveny.",
			"{0} nem használ modokat. A közös játékhoz a modjaid erre a munkamenetre fel vannak függesztve.",
			"{0} は MOD を使用していません。一緒にプレイするため、このセッションの間あなたの MOD は停止されます。",
			"{0} 님은 모드를 사용하지 않습니다. 함께 플레이하기 위해 이번 세션 동안 내 모드는 일시 중지됩니다.",
			"{0} 未使用任何模組。為了一起遊玩，您的模組在本次遊戲階段暫停使用。")
		.Add("REFII_MODSYNC_NONE_HOST", "The host runs no mods. To play together, your mods are suspended for this session.",
			"L'hôte n'utilise aucun mod. Pour jouer ensemble, vos mods sont suspendus pour cette session.",
			"Der Host verwendet keine Mods. Damit ihr zusammen spielen könnt, sind deine Mods für diese Sitzung ausgesetzt.",
			"L'host non usa mod. Per giocare insieme, le tue mod sono sospese per questa sessione.",
			"El anfitrión no usa mods. Para jugar juntos, tus mods se suspenden durante esta sesión.",
			"Хост не использует моды. Чтобы играть вместе, ваши моды приостановлены на эту сессию.",
			"Gospodarz nie używa modów. Aby grać razem, twoje mody są zawieszone na tę sesję.",
			"Hostitel nepoužívá žádné módy. Abyste mohli hrát spolu, tvoje módy jsou pro tuto relaci pozastaveny.",
			"A házigazda nem használ modokat. A közös játékhoz a modjaid erre a munkamenetre fel vannak függesztve.",
			"ホストは MOD を使用していません。一緒にプレイするため、このセッションの間あなたの MOD は停止されます。",
			"호스트는 모드를 사용하지 않습니다. 함께 플레이하기 위해 이번 세션 동안 내 모드는 일시 중지됩니다.",
			"主持人未使用任何模組。為了一起遊玩，您的模組在本次遊戲階段暫停使用。")
		.Add("REFII_MODSYNC_ONE_NAMED",
			"{0} runs 1 mod. To play together, your game uses {0}'s mods, in {0}'s order, for this session.",
			"{0} utilise 1 mod. Pour jouer ensemble, votre jeu utilise les mods de {0}, dans l'ordre de {0}, pour cette session.",
			"{0} verwendet 1 Mod. Damit ihr zusammen spielen könnt, nutzt dein Spiel in dieser Sitzung die Mods von {0} in der Reihenfolge von {0}.",
			"{0} usa 1 mod. Per giocare insieme, per questa sessione il tuo gioco usa le mod di {0}, nell'ordine di {0}.",
			"{0} usa 1 mod. Para jugar juntos, tu juego usa los mods de {0}, en el orden de {0}, durante esta sesión.",
			"{0} использует 1 мод. Чтобы играть вместе, в этой сессии ваша игра использует моды игрока {0} в порядке игрока {0}.",
			"{0} używa 1 moda. Aby grać razem, w tej sesji twoja gra używa modów gracza {0}, w kolejności gracza {0}.",
			"{0} používá 1 mód. Abyste mohli hrát spolu, tvoje hra v této relaci používá módy hráče {0} v pořadí hráče {0}.",
			"{0} 1 modot használ. A közös játékhoz a játékod erre a munkamenetre {0} modjait használja, {0} sorrendjében.",
			"{0} は MOD を 1 個使用しています。一緒にプレイするため、このセッションでは {0} の MOD を {0} の順序で使用します。",
			"{0} 님은 모드 1개를 사용합니다. 함께 플레이하기 위해 이번 세션에서는 {0} 님의 모드를 {0} 님의 순서대로 사용합니다.",
			"{0} 使用 1 個模組。為了一起遊玩，本次遊戲階段您的遊戲會依 {0} 的順序使用 {0} 的模組。")
		.Add("REFII_MODSYNC_MANY_NAMED",
			"{0} runs {1} mods. To play together, your game uses {0}'s mods, in {0}'s order, for this session.",
			"{0} utilise {1} mods. Pour jouer ensemble, votre jeu utilise les mods de {0}, dans l'ordre de {0}, pour cette session.",
			"{0} verwendet {1} Mods. Damit ihr zusammen spielen könnt, nutzt dein Spiel in dieser Sitzung die Mods von {0} in der Reihenfolge von {0}.",
			"{0} usa {1} mod. Per giocare insieme, per questa sessione il tuo gioco usa le mod di {0}, nell'ordine di {0}.",
			"{0} usa {1} mods. Para jugar juntos, tu juego usa los mods de {0}, en el orden de {0}, durante esta sesión.",
			"Моды игрока {0}: {1}. Чтобы играть вместе, в этой сессии ваша игра использует моды игрока {0} в порядке игрока {0}.",
			"Mody gracza {0}: {1}. Aby grać razem, w tej sesji twoja gra używa modów gracza {0}, w kolejności gracza {0}.",
			"Módy hráče {0}: {1}. Abyste mohli hrát spolu, tvoje hra v této relaci používá módy hráče {0} v pořadí hráče {0}.",
			"{0} {1} modot használ. A közös játékhoz a játékod erre a munkamenetre {0} modjait használja, {0} sorrendjében.",
			"{0} は MOD を {1} 個使用しています。一緒にプレイするため、このセッションでは {0} の MOD を {0} の順序で使用します。",
			"{0} 님은 모드 {1}개를 사용합니다. 함께 플레이하기 위해 이번 세션에서는 {0} 님의 모드를 {0} 님의 순서대로 사용합니다.",
			"{0} 使用 {1} 個模組。為了一起遊玩，本次遊戲階段您的遊戲會依 {0} 的順序使用 {0} 的模組。")
		.Add("REFII_MODSYNC_ONE_HOST",
			"The host runs 1 mod. To play together, your game uses the host's mods, in the host's order, for this session.",
			"L'hôte utilise 1 mod. Pour jouer ensemble, votre jeu utilise les mods de l'hôte, dans l'ordre de l'hôte, pour cette session.",
			"Der Host verwendet 1 Mod. Damit ihr zusammen spielen könnt, nutzt dein Spiel in dieser Sitzung die Mods des Hosts in seiner Reihenfolge.",
			"L'host usa 1 mod. Per giocare insieme, per questa sessione il tuo gioco usa le mod dell'host, nel suo ordine.",
			"El anfitrión usa 1 mod. Para jugar juntos, tu juego usa los mods del anfitrión, en su orden, durante esta sesión.",
			"Хост использует 1 мод. Чтобы играть вместе, в этой сессии ваша игра использует моды хоста в его порядке.",
			"Gospodarz używa 1 moda. Aby grać razem, w tej sesji twoja gra używa modów gospodarza, w jego kolejności.",
			"Hostitel používá 1 mód. Abyste mohli hrát spolu, tvoje hra v této relaci používá módy hostitele v jeho pořadí.",
			"A házigazda 1 modot használ. A közös játékhoz a játékod erre a munkamenetre a házigazda modjait használja, az ő sorrendjében.",
			"ホストは MOD を 1 個使用しています。一緒にプレイするため、このセッションではホストの MOD をホストの順序で使用します。",
			"호스트는 모드 1개를 사용합니다. 함께 플레이하기 위해 이번 세션에서는 호스트의 모드를 호스트의 순서대로 사용합니다.",
			"主持人使用 1 個模組。為了一起遊玩，本次遊戲階段您的遊戲會依主持人的順序使用主持人的模組。")
		.Add("REFII_MODSYNC_MANY_HOST",
			"The host runs {0} mods. To play together, your game uses the host's mods, in the host's order, for this session.",
			"L'hôte utilise {0} mods. Pour jouer ensemble, votre jeu utilise les mods de l'hôte, dans l'ordre de l'hôte, pour cette session.",
			"Der Host verwendet {0} Mods. Damit ihr zusammen spielen könnt, nutzt dein Spiel in dieser Sitzung die Mods des Hosts in seiner Reihenfolge.",
			"L'host usa {0} mod. Per giocare insieme, per questa sessione il tuo gioco usa le mod dell'host, nel suo ordine.",
			"El anfitrión usa {0} mods. Para jugar juntos, tu juego usa los mods del anfitrión, en su orden, durante esta sesión.",
			"Моды хоста: {0}. Чтобы играть вместе, в этой сессии ваша игра использует моды хоста в его порядке.",
			"Mody gospodarza: {0}. Aby grać razem, w tej sesji twoja gra używa modów gospodarza, w jego kolejności.",
			"Módy hostitele: {0}. Abyste mohli hrát spolu, tvoje hra v této relaci používá módy hostitele v jeho pořadí.",
			"A házigazda {0} modot használ. A közös játékhoz a játékod erre a munkamenetre a házigazda modjait használja, az ő sorrendjében.",
			"ホストは MOD を {0} 個使用しています。一緒にプレイするため、このセッションではホストの MOD をホストの順序で使用します。",
			"호스트는 모드 {0}개를 사용합니다. 함께 플레이하기 위해 이번 세션에서는 호스트의 모드를 호스트의 순서대로 사용합니다.",
			"主持人使用 {0} 個模組。為了一起遊玩，本次遊戲階段您的遊戲會依主持人的順序使用主持人的模組。")
		.Add("REFII_MODSYNC_DOWNLOAD_NAMED", "Download from {0}'s machine ({1} of {2} allowed):",
			"Téléchargement depuis la machine de {0} ({1} sur {2} autorisés) :",
			"Download vom Rechner von {0} ({1} von {2} erlaubt):",
			"Download dal computer di {0} ({1} su {2} consentiti):",
			"Descarga desde el equipo de {0} ({1} de {2} permitidos):",
			"Загрузка с компьютера игрока {0} ({1} из {2} допустимых):",
			"Pobieranie z komputera gracza {0} ({1} z {2} dozwolonych):",
			"Stažení z počítače hráče {0} ({1} z povolených {2}):",
			"Letöltés {0} gépéről ({1} / {2} engedélyezett):",
			"{0} のマシンからダウンロード ({1} / 上限 {2}):",
			"{0} 님의 컴퓨터에서 다운로드 ({1} / 허용량 {2}):",
			"從 {0} 的電腦下載 ({1}，上限 {2})：")
		.Add("REFII_MODSYNC_DOWNLOAD_HOST", "Download from the host's machine ({0} of {1} allowed):",
			"Téléchargement depuis la machine de l'hôte ({0} sur {1} autorisés) :",
			"Download vom Rechner des Hosts ({0} von {1} erlaubt):",
			"Download dal computer dell'host ({0} su {1} consentiti):",
			"Descarga desde el equipo del anfitrión ({0} de {1} permitidos):",
			"Загрузка с компьютера хоста ({0} из {1} допустимых):",
			"Pobieranie z komputera gospodarza ({0} z {1} dozwolonych):",
			"Stažení z počítače hostitele ({0} z povolených {1}):",
			"Letöltés a házigazda gépéről ({0} / {1} engedélyezett):",
			"ホストのマシンからダウンロード ({0} / 上限 {1}):",
			"호스트의 컴퓨터에서 다운로드 ({0} / 허용량 {1}):",
			"從主持人的電腦下載 ({0}，上限 {1})：")
		.Add("REFII_MODSYNC_RECEIVED_BEFORE", " (received before)", " (déjà reçu)", " (bereits empfangen)",
			" (già ricevuta)", " (recibido antes)", " (получен ранее)", " (otrzymany wcześniej)", " (přijato dříve)",
			" (korábban fogadva)", " (受信済み)", " (이전에 받음)", " (先前已接收)")
		.Add("REFII_MODSYNC_AS_IS", "Already on this machine, used as-is:", "Déjà sur cette machine, utilisés tels quels :",
			"Bereits auf diesem Rechner, unverändert verwendet:", "Già su questo computer, usate così come sono:",
			"Ya en este equipo, se usan tal cual:", "Уже есть на этом компьютере, используются как есть:",
			"Już na tym komputerze, używane bez zmian:", "Už na tomto počítači, použijí se beze změny:",
			"Már ezen a gépen, változatlanul használva:", "このマシンにすでにあり、そのまま使用:",
			"이미 이 컴퓨터에 있으며 그대로 사용:", "已在這台電腦上，直接使用：")
		.Add("REFII_MODSYNC_REPLACED", "Yours, replaced by the host's version for this session:",
			"Les vôtres, remplacés par la version de l'hôte pour cette session :",
			"Deine, für diese Sitzung durch die Version des Hosts ersetzt:",
			"Le tue, sostituite dalla versione dell'host per questa sessione:",
			"Los tuyos, sustituidos por la versión del anfitrión durante esta sesión:",
			"Ваши, заменённые версией хоста на эту сессию:",
			"Twoje, zastąpione wersją gospodarza na tę sesję:",
			"Tvoje, pro tuto relaci nahrazené verzí hostitele:",
			"A tieid, erre a munkamenetre a házigazda verziójára cserélve:",
			"あなたの MOD (このセッションではホストのバージョンに置き換え):",
			"내 모드 (이번 세션에서는 호스트의 버전으로 교체):",
			"您的模組 (本次遊戲階段以主持人的版本取代)：")
		.Add("REFII_MODSYNC_SUSPENDED", "Yours, suspended for this session:", "Les vôtres, suspendus pour cette session :",
			"Deine, für diese Sitzung ausgesetzt:", "Le tue, sospese per questa sessione:",
			"Los tuyos, suspendidos durante esta sesión:", "Ваши, приостановленные на эту сессию:",
			"Twoje, zawieszone na tę sesję:", "Tvoje, pro tuto relaci pozastavené:",
			"A tieid, erre a munkamenetre felfüggesztve:", "あなたの MOD (このセッションでは停止):",
			"내 모드 (이번 세션 동안 일시 중지):", "您的模組 (本次遊戲階段暫停使用)：")
		.Add("REFII_MODSYNC_SCRIPTS_NAMED",
			"Mods contain scripts that run inside your game. These come from {0}'s machine, not from a store, and are kept only for playing with {0}.",
			"Les mods contiennent des scripts exécutés dans votre jeu. Ceux-ci proviennent de la machine de {0}, et non d'une boutique, et ne sont conservés que pour jouer avec {0}.",
			"Mods enthalten Skripte, die in deinem Spiel laufen. Diese stammen vom Rechner von {0}, nicht aus einem Store, und werden nur zum Spielen mit {0} aufbewahrt.",
			"Le mod contengono script che vengono eseguiti nel tuo gioco. Queste provengono dal computer di {0}, non da uno store, e vengono conservate solo per giocare con {0}.",
			"Los mods contienen scripts que se ejecutan en tu juego. Estos proceden del equipo de {0}, no de una tienda, y solo se conservan para jugar con {0}.",
			"Моды содержат скрипты, которые выполняются в вашей игре. Эти моды получены с компьютера игрока {0}, а не из магазина, и хранятся только для игры с {0}.",
			"Mody zawierają skrypty uruchamiane w twojej grze. Te pochodzą z komputera gracza {0}, nie ze sklepu, i są przechowywane tylko do gry z graczem {0}.",
			"Módy obsahují skripty, které běží ve tvé hře. Tyto pocházejí z počítače hráče {0}, ne z obchodu, a uchovávají se jen pro hraní s hráčem {0}.",
			"A modok szkripteket tartalmaznak, amelyek a játékodban futnak. Ezek {0} gépéről származnak, nem áruházból, és csak a(z) {0} játékossal való közös játékhoz maradnak meg.",
			"MOD にはゲーム内で実行されるスクリプトが含まれます。これらはストアではなく {0} のマシンから届いたもので、{0} とのプレイにのみ保持されます。",
			"모드에는 게임 안에서 실행되는 스크립트가 들어 있습니다. 이 모드들은 스토어가 아닌 {0} 님의 컴퓨터에서 왔으며, {0} 님과 플레이할 때만 보관됩니다.",
			"模組包含會在您的遊戲中執行的指令碼。這些模組來自 {0} 的電腦而非商店，僅保留用於與 {0} 一起遊玩。")
		.Add("REFII_MODSYNC_SCRIPTS_HOST",
			"Mods contain scripts that run inside your game. These come from the host's machine, not from a store, and are kept only for playing with the host.",
			"Les mods contiennent des scripts exécutés dans votre jeu. Ceux-ci proviennent de la machine de l'hôte, et non d'une boutique, et ne sont conservés que pour jouer avec l'hôte.",
			"Mods enthalten Skripte, die in deinem Spiel laufen. Diese stammen vom Rechner des Hosts, nicht aus einem Store, und werden nur zum Spielen mit dem Host aufbewahrt.",
			"Le mod contengono script che vengono eseguiti nel tuo gioco. Queste provengono dal computer dell'host, non da uno store, e vengono conservate solo per giocare con l'host.",
			"Los mods contienen scripts que se ejecutan en tu juego. Estos proceden del equipo del anfitrión, no de una tienda, y solo se conservan para jugar con el anfitrión.",
			"Моды содержат скрипты, которые выполняются в вашей игре. Эти моды получены с компьютера хоста, а не из магазина, и хранятся только для игры с хостом.",
			"Mody zawierają skrypty uruchamiane w twojej grze. Te pochodzą z komputera gospodarza, nie ze sklepu, i są przechowywane tylko do gry z gospodarzem.",
			"Módy obsahují skripty, které běží ve tvé hře. Tyto pocházejí z počítače hostitele, ne z obchodu, a uchovávají se jen pro hraní s hostitelem.",
			"A modok szkripteket tartalmaznak, amelyek a játékodban futnak. Ezek a házigazda gépéről származnak, nem áruházból, és csak a házigazdával való játékhoz maradnak meg.",
			"MOD にはゲーム内で実行されるスクリプトが含まれます。これらはストアではなくホストのマシンから届いたもので、ホストとのプレイにのみ保持されます。",
			"모드에는 게임 안에서 실행되는 스크립트가 들어 있습니다. 이 모드들은 스토어가 아닌 호스트의 컴퓨터에서 왔으며, 호스트와 플레이할 때만 보관됩니다.",
			"模組包含會在您的遊戲中執行的指令碼。這些模組來自主持人的電腦而非商店，僅保留用於與主持人一起遊玩。")
		.Add("REFII_MODSYNC_UNCHANGED", "Your own mod list and settings are not changed and come back when the session ends.",
			"Votre liste de mods et vos réglages ne sont pas modifiés et reviennent à la fin de la session.",
			"Deine eigene Mod-Liste und deine Einstellungen werden nicht geändert und kehren nach der Sitzung zurück.",
			"Il tuo elenco di mod e le tue impostazioni non vengono modificati e tornano alla fine della sessione.",
			"Tu lista de mods y tus ajustes no se modifican y vuelven cuando termina la sesión.",
			"Ваш список модов и настройки не меняются и вернутся после окончания сессии.",
			"Twoja lista modów i ustawienia nie zmieniają się i wrócą po zakończeniu sesji.",
			"Tvůj seznam módů a nastavení se nemění a vrátí se, až relace skončí.",
			"A saját modlistád és beállításaid nem változnak, és a munkamenet végén visszaállnak.",
			"あなたの MOD リストと設定は変更されず、セッション終了時に元に戻ります。",
			"내 모드 목록과 설정은 바뀌지 않으며 세션이 끝나면 돌아옵니다.",
			"您自己的模組清單與設定不會變更，遊戲階段結束後即會恢復。")
		.Add("REFII_MODSYNC_ANSWER", "{0} to continue, or {1} to leave the session.",
			"{0} pour continuer, ou {1} pour quitter la session.", "{0}, um fortzufahren, oder {1}, um die Sitzung zu verlassen.",
			"{0} per continuare, oppure {1} per lasciare la sessione.", "{0} para continuar o {1} para abandonar la sesión.",
			"{0} — продолжить, {1} — покинуть сессию.", "{0}, aby kontynuować, lub {1}, aby opuścić sesję.",
			"{0} pro pokračování, nebo {1} pro opuštění relace.", "{0} a folytatáshoz, vagy {1} a munkamenet elhagyásához.",
			"続けるには「{0}」、セッションから退出するには「{1}」を選んでください。",
			"계속하려면 [{0}], 세션에서 나가려면 [{1}]을(를) 선택하십시오.",
			"選擇「{0}」繼續，或選擇「{1}」離開本次遊戲階段。")
		.Add("REFII_MODSYNC_PROGRESS_NAMED", "Receiving {0} from {1}… {2} / {3} (mod {4} of {5})",
			"Réception de {0} depuis {1}… {2} / {3} (mod {4} sur {5})",
			"{0} wird von {1} empfangen… {2} / {3} (Mod {4} von {5})",
			"Ricezione di {0} da {1}… {2} / {3} (mod {4} di {5})",
			"Recibiendo {0} de {1}… {2} / {3} (mod {4} de {5})",
			"Получение {0} от игрока {1}… {2} / {3} (мод {4} из {5})",
			"Odbieranie {0} od gracza {1}… {2} / {3} (mod {4} z {5})",
			"Přijímání {0} od hráče {1}… {2} / {3} (mód {4} z {5})",
			"{0} fogadása tőle: {1}… {2} / {3} ({4}. mod / {5})",
			"{1} から {0} を受信中… {2} / {3} (MOD {4} / {5})",
			"{1} 님에게서 {0} 받는 중… {2} / {3} (모드 {4}/{5})",
			"正在從 {1} 接收 {0}… {2} / {3} (模組 {4}/{5})")
		.Add("REFII_MODSYNC_PROGRESS_HOST", "Receiving {0} from the host… {1} / {2} (mod {3} of {4})",
			"Réception de {0} depuis l'hôte… {1} / {2} (mod {3} sur {4})",
			"{0} wird vom Host empfangen… {1} / {2} (Mod {3} von {4})",
			"Ricezione di {0} dall'host… {1} / {2} (mod {3} di {4})",
			"Recibiendo {0} del anfitrión… {1} / {2} (mod {3} de {4})",
			"Получение {0} от хоста… {1} / {2} (мод {3} из {4})",
			"Odbieranie {0} od gospodarza… {1} / {2} (mod {3} z {4})",
			"Přijímání {0} od hostitele… {1} / {2} (mód {3} z {4})",
			"{0} fogadása a házigazdától… {1} / {2} ({3}. mod / {4})",
			"ホストから {0} を受信中… {1} / {2} (MOD {3} / {4})",
			"호스트에게서 {0} 받는 중… {1} / {2} (모드 {3}/{4})",
			"正在從主持人接收 {0}… {1} / {2} (模組 {3}/{4})")
		// Photo mode's panel, its controls dialog and its wheel wedge (Engine_UiPhotoMode, Engine_PhotoMode, GameUi.ModWheel).
		.Add("REFII_PHOTO_MODE", "Photo Mode", "Mode photo", "Fotomodus", "Modalità foto", "Modo foto", "Фоторежим",
			"Tryb fotograficzny", "Fotorežim", "Fotómód", "フォトモード", "사진 모드", "拍照模式")
		.Add("REFII_PHOTO_PAUSED", "Game paused", "Jeu en pause", "Spiel pausiert", "Gioco in pausa", "Juego en pausa",
			"Игра приостановлена", "Gra wstrzymana", "Hra pozastavena", "Játék szüneteltetve", "ゲーム一時停止中", "게임 일시 정지됨", "遊戲已暫停")
		.Add("REFII_PHOTO_TAKE", "Take photo", "Prendre une photo", "Foto aufnehmen", "Scatta foto", "Hacer foto",
			"Сделать снимок", "Zrób zdjęcie", "Vyfotit", "Fénykép készítése", "撮影", "사진 찍기", "拍照")
		.Add("REFII_PHOTO_RESET", "Reset", "Réinitialiser", "Zurücksetzen", "Ripristina", "Restablecer", "Сбросить",
			"Resetuj", "Obnovit", "Visszaállítás", "リセット", "초기화", "重設")
		.Add("REFII_HIDE_UI", "Hide UI", "Masquer l'interface", "UI ausblenden", "Nascondi interfaccia", "Ocultar interfaz",
			"Скрыть интерфейс", "Ukryj interfejs", "Skrýt rozhraní", "Felület elrejtése", "UIを隠す", "UI 숨기기", "隱藏介面")
		.Add("REFII_SHOW_CONTROLS", "Controls", "Commandes", "Steuerung", "Comandi", "Controles", "Управление", "Sterowanie",
			"Ovládání", "Irányítás", "操作方法", "조작법", "操作方式")
		.Add("REFII_PHOTO_SAVED_IN", "Photos: {0}", "Photos : {0}", "Fotos: {0}", "Foto: {0}", "Fotos: {0}", "Снимки: {0}",
			"Zdjęcia: {0}", "Fotky: {0}", "Fényképek: {0}", "写真: {0}", "사진: {0}", "照片：{0}")
		.Add("REFII_PHOTO_BACK_TO", "Back to Photo Mode", "Retour au mode photo", "Zurück zum Fotomodus",
			"Torna alla modalità foto", "Volver al modo foto", "Вернуться в фоторежим", "Wróć do trybu fotograficznego",
			"Zpět do fotorežimu", "Vissza a fotómódba", "フォトモードに戻る", "사진 모드로 돌아가기", "返回拍照模式")
		.Add("REFII_PHOTO_FILTER", "Filter", "Filtre", "Filter", "Filtro", "Filtro", "Фильтр", "Filtr", "Filtr", "Szűrő",
			"フィルター", "필터", "濾鏡")
		.Add("REFII_PHOTO_FIELD_OF_VIEW", "Field of view", "Champ de vision", "Sichtfeld", "Campo visivo", "Campo de visión",
			"Поле зрения", "Pole widzenia", "Zorné pole", "Látószög", "視野角", "시야각", "視野")
		.Add("REFII_PHOTO_CAMERA_TILT", "Camera tilt", "Inclinaison", "Kameraneigung", "Inclinazione",
			"Inclinación de cámara", "Наклон камеры", "Pochylenie kamery", "Náklon kamery", "Kamera dőlése", "カメラの傾き",
			"카메라 기울기", "鏡頭傾斜")
		.Add("REFII_PHOTO_MOVE_SPEED", "Move speed", "Vitesse de déplacement", "Bewegungstempo", "Velocità di movimento",
			"Velocidad de movimiento", "Скорость движения", "Szybkość ruchu", "Rychlost pohybu", "Mozgási sebesség", "移動速度",
			"이동 속도", "移動速度")
		.Add("REFII_PHOTO_EXPOSURE", "Exposure", "Exposition", "Belichtung", "Esposizione", "Exposición", "Экспозиция",
			"Ekspozycja", "Expozice", "Expozíció", "露出", "노출", "曝光")
		.Add("REFII_PHOTO_CONTRAST", "Contrast", "Contraste", "Kontrast", "Contrasto", "Contraste", "Контраст", "Kontrast",
			"Kontrast", "Kontraszt", "コントラスト", "대비", "對比")
		.Add("REFII_PHOTO_SATURATION", "Saturation", "Saturation", "Sättigung", "Saturazione", "Saturación", "Насыщенность",
			"Nasycenie", "Sytost", "Telítettség", "彩度", "채도", "飽和度")
		.Add("REFII_PHOTO_VIGNETTE", "Vignette", "Vignettage", "Vignette", "Vignettatura", "Viñeta", "Виньетка", "Winieta",
			"Vinětace", "Vignetta", "周辺減光", "비네트", "暈影")
		.Add("REFII_PHOTO_FILTER_ORIGINAL", "Original", "Original", "Original", "Originale", "Original", "Оригинал",
			"Oryginał", "Původní", "Eredeti", "オリジナル", "원본", "原始")
		.Add("REFII_PHOTO_FILTER_VIVID", "Vivid", "Éclatant", "Lebhaft", "Vivido", "Vívido", "Яркий", "Żywy", "Živé",
			"Élénk", "ビビッド", "선명하게", "鮮豔")
		.Add("REFII_PHOTO_FILTER_WARM", "Warm", "Chaud", "Warm", "Caldo", "Cálido", "Тёплый", "Ciepły", "Teplé", "Meleg",
			"暖色", "따뜻하게", "暖色")
		.Add("REFII_PHOTO_FILTER_COOL", "Cool", "Froid", "Kühl", "Freddo", "Frío", "Холодный", "Chłodny", "Studené", "Hideg",
			"寒色", "차갑게", "冷色")
		.Add("REFII_PHOTO_FILTER_SEPIA", "Sepia", "Sépia", "Sepia", "Seppia", "Sepia", "Сепия", "Sepia", "Sépie", "Szépia",
			"セピア", "세피아", "懷舊")
		.Add("REFII_PHOTO_FILTER_MONOCHROME", "Monochrome", "Monochrome", "Monochrom", "Monocromatico", "Monocromo",
			"Монохром", "Monochromatyczny", "Černobílé", "Fekete-fehér", "モノクロ", "흑백", "單色")
		.Add("REFII_PHOTO_FILTER_NOIR", "Noir", "Noir", "Noir", "Noir", "Noir", "Нуар", "Noir", "Noir", "Noir", "ノワール",
			"누아르", "黑色電影")
		// Photo mode's Controls dialog: the action beside each key or button (the keys' names are drawn as they are).
		.Add("REFII_PHOTO_MOVE", "Move", "Se déplacer", "Bewegen", "Muovi", "Mover", "Движение", "Ruch", "Pohyb", "Mozgás",
			"移動", "이동", "移動")
		.Add("REFII_PHOTO_LOOK", "Look", "Regarder", "Umsehen", "Guarda", "Mirar", "Обзор", "Rozglądanie", "Rozhlížení",
			"Nézelődés", "視点", "시점", "視角")
		.Add("REFII_PHOTO_HOLD", "Hold {0}", "Maintenir {0}", "{0} halten", "Tieni premuto {0}", "Mantén {0}",
			"Удерживать {0}", "Przytrzymaj {0}", "Drž {0}", "{0} nyomva tartása", "{0}長押し", "{0} 길게 누르기", "按住 {0}")
		.Add("REFII_PHOTO_LOWER_RAISE", "Lower / raise", "Descendre / monter", "Senken / heben", "Abbassa / alza",
			"Bajar / subir", "Ниже / выше", "Obniż / podnieś", "Dolů / nahoru", "Le / fel", "下降 / 上昇", "내리기 / 올리기", "下降 / 上升")
		.Add("REFII_PHOTO_LOWER", "Lower", "Descendre", "Senken", "Abbassa", "Bajar", "Ниже", "Obniż", "Dolů", "Le", "下降",
			"내리기", "下降")
		.Add("REFII_PHOTO_RAISE", "Raise", "Monter", "Heben", "Alza", "Subir", "Выше", "Podnieś", "Nahoru", "Fel", "上昇",
			"올리기", "上升")
		.Add("REFII_PHOTO_ZOOM", "Zoom", "Zoom", "Zoomen", "Zoom", "Zoom", "Масштаб", "Przybliżenie", "Přiblížení",
			"Nagyítás", "ズーム", "확대/축소", "縮放")
		.Add("REFII_PHOTO_FASTER", "Faster", "Plus vite", "Schneller", "Più veloce", "Más rápido", "Быстрее", "Szybciej",
			"Rychleji", "Gyorsabban", "速く", "빠르게", "加速")
		.Add("REFII_PHOTO_SLOWER", "Slower", "Plus lent", "Langsamer", "Più lento", "Más lento", "Медленнее", "Wolniej",
			"Pomaleji", "Lassabban", "遅く", "느리게", "減速")
		.Add("REFII_PHOTO_SELECT_ADJUST", "Select / adjust", "Choisir / régler", "Wählen / einstellen", "Seleziona / regola",
			"Seleccionar / ajustar", "Выбор / настройка", "Wybierz / dostosuj", "Vybrat / upravit", "Kiválasztás / beállítás",
			"選択 / 調整", "선택 / 조정", "選擇 / 調整")
		.Add("REFII_PHOTO_CHANGE_FILTER", "Change filter", "Changer de filtre", "Filter wechseln", "Cambia filtro",
			"Cambiar filtro", "Сменить фильтр", "Zmień filtr", "Změnit filtr", "Szűrő váltása", "フィルター切り替え", "필터 변경", "切換濾鏡")
		.Add("REFII_PHOTO_HOLD_FASTER", "Hold for faster movement", "Maintenir pour aller plus vite",
			"Halten für schnellere Bewegung", "Tieni premuto per muoverti più velocemente", "Mantén para moverte más rápido",
			"Удерживать для ускорения", "Przytrzymaj, aby poruszać się szybciej", "Drž pro rychlejší pohyb",
			"Tartsd nyomva a gyorsabb mozgáshoz", "長押しで高速移動", "길게 눌러 빠르게 이동", "按住以加速移動")
		.Add("REFII_PHOTO_EXIT", "Exit Photo Mode", "Quitter le mode photo", "Fotomodus beenden", "Esci dalla modalità foto",
			"Salir del modo foto", "Выйти из фоторежима", "Wyjdź z trybu fotograficznego", "Ukončit fotorežim",
			"Kilépés a fotómódból", "フォトモードを終了", "사진 모드 끝내기", "結束拍照模式")
		// The dynamic sky's page: its title, rows and choices (Engine_UiWeatherOptions; the title is REFII_F2_DYNAMIC_SKY's words, here for both titles).
		.Add("REFII_WEATHER_TITLE", "Dynamic Sky and Weather", "Ciel et météo dynamiques", "Dynamischer Himmel und Wetter",
			"Cielo e meteo dinamici", "Cielo y clima dinámicos", "Динамическое небо и погода", "Dynamiczne niebo i pogoda",
			"Dynamická obloha a počasí", "Dinamikus égbolt és időjárás", "ダイナミックな空と天候", "동적 하늘과 날씨", "動態天空與天氣")
		.Add("REFII_WEATHER_ENABLE", "Enable/Disable", "Activer/Désactiver", "Aktivieren/Deaktivieren", "Attiva/Disattiva",
			"Activar/Desactivar", "Включить/выключить", "Włącz/wyłącz", "Zapnout/vypnout", "Be/ki", "有効/無効", "켜기/끄기", "啟用/停用")
		.Add("REFII_WEATHER_VOLUMETRIC_CLOUDS", "Volumetric Clouds", "Nuages volumétriques", "Volumetrische Wolken",
			"Nuvole volumetriche", "Nubes volumétricas", "Объёмные облака", "Chmury wolumetryczne", "Objemová oblaka",
			"Térfogati felhők", "ボリュメトリック雲", "볼류메트릭 구름", "體積雲")
		.Add("REFII_WEATHER_CLOUD_SHADOWS", "Dynamic Shadows", "Ombres dynamiques", "Dynamische Schatten", "Ombre dinamiche",
			"Sombras dinámicas", "Динамические тени", "Dynamiczne cienie", "Dynamické stíny", "Dinamikus árnyékok", "動的な影", "동적 그림자", "動態陰影")
		.Add("REFII_WEATHER_WEATHER_OVERRIDE", "Weather Override", "Forcer la météo", "Wetter festlegen", "Forza meteo",
			"Forzar clima", "Задать погоду", "Wymuś pogodę", "Vynutit počasí", "Időjárás rögzítése", "天候の指定", "날씨 지정", "指定天氣")
		.Add("REFII_WEATHER_LIGHTING_OVERRIDE", "Lighting Override", "Forcer l'éclairage", "Beleuchtung festlegen",
			"Forza illuminazione", "Forzar iluminación", "Задать освещение", "Wymuś oświetlenie", "Vynutit osvětlení",
			"Megvilágítás rögzítése", "ライティングの指定", "조명 지정", "指定光照")
		.Add("REFII_WEATHER_TIME_OVERRIDE", "Time of Day Override", "Forcer l'heure", "Tageszeit festlegen",
			"Forza ora del giorno", "Forzar hora del día", "Задать время суток", "Wymuś porę dnia", "Vynutit denní dobu",
			"Napszak rögzítése", "時間帯の指定", "시간대 지정", "指定時段")
		.Add("REFII_WEATHER_AURORA", "Aurora", "Aurore boréale", "Polarlicht", "Aurora", "Aurora", "Полярное сияние",
			"Zorza polarna", "Polární záře", "Sarki fény", "オーロラ", "오로라", "極光")
		.Add("REFII_WEATHER_SURFACE_WEATHER", "Surface Weather", "Météo au sol", "Wetter am Boden", "Meteo al suolo",
			"Clima en superficie", "Погода на поверхностях", "Pogoda na powierzchniach", "Počasí na povrchu",
			"Felszíni időjárás", "地表の天候", "지표 날씨", "地表天氣")
		.Add("REFII_WEATHER_AUTO", "Auto", "Auto", "Automatisch", "Auto", "Automático", "Авто", "Auto", "Automaticky",
			"Automatikus", "自動", "자동", "自動")
		.Add("REFII_WEATHER_AUTO_AURORA", "Auto (10%)", "Auto (10 %)", "Automatisch (10 %)", "Auto (10%)",
			"Automático (10 %)", "Авто (10%)", "Auto (10%)", "Automaticky (10 %)", "Automatikus (10%)", "自動 (10%)", "자동 (10%)",
			"自動 (10%)")
		.Add("REFII_WEATHER_CLEAR", "Clear", "Dégagé", "Klar", "Sereno", "Despejado", "Ясно", "Bezchmurnie", "Jasno",
			"Derült", "晴れ", "맑음", "晴朗")
		.Add("REFII_WEATHER_PARTLY_CLOUDY", "Partly Cloudy", "Partiellement nuageux", "Teilweise bewölkt",
			"Parzialmente nuvoloso", "Parcialmente nublado", "Переменная облачность", "Częściowe zachmurzenie", "Polojasno",
			"Részben felhős", "晴れ時々曇り", "구름 조금", "局部多雲")
		.Add("REFII_WEATHER_CLOUDY", "Cloudy", "Nuageux", "Bewölkt", "Nuvoloso", "Nublado", "Облачно", "Pochmurno",
			"Oblačno", "Felhős", "曇り", "흐림", "多雲")
		.Add("REFII_WEATHER_OVERCAST", "Overcast", "Couvert", "Bedeckt", "Coperto", "Cubierto", "Пасмурно",
			"Całkowite zachmurzenie", "Zataženo", "Borult", "曇天", "잔뜩 흐림", "陰天")
		.Add("REFII_WEATHER_RAIN", "Rain", "Pluie", "Regen", "Pioggia", "Lluvia", "Дождь", "Deszcz", "Déšť", "Eső", "雨", "비",
			"雨")
		.Add("REFII_WEATHER_STORM", "Storm", "Orage", "Gewitter", "Temporale", "Tormenta", "Гроза", "Burza", "Bouřka",
			"Vihar", "嵐", "폭풍", "暴風雨")
		.Add("REFII_WEATHER_SNOW", "Snow", "Neige", "Schnee", "Neve", "Nieve", "Снег", "Śnieg", "Sníh", "Havazás", "雪", "눈",
			"雪")
		.Add("REFII_WEATHER_FOG", "Fog", "Brouillard", "Nebel", "Nebbia", "Niebla", "Туман", "Mgła", "Mlha", "Köd", "霧",
			"안개", "霧")
		.Add("REFII_WEATHER_LIGHT_RAIN", "Light Rain", "Pluie légère", "Leichter Regen", "Pioggia leggera", "Lluvia ligera",
			"Небольшой дождь", "Lekki deszcz", "Slabý déšť", "Gyenge eső", "小雨", "약한 비", "小雨")
		.Add("REFII_WEATHER_LIGHT_SNOW", "Light Snow", "Neige légère", "Leichter Schnee", "Neve leggera", "Nieve ligera",
			"Небольшой снег", "Lekki śnieg", "Slabé sněžení", "Gyenge havazás", "小雪", "약한 눈", "小雪")
		.Add("REFII_WEATHER_BLIZZARD", "Blizzard", "Blizzard", "Schneesturm", "Bufera di neve", "Ventisca", "Метель",
			"Zamieć", "Vánice", "Hóvihar", "吹雪", "눈보라", "暴風雪")
		// Photo mode (GamePhotoMode): refused while a second player is in the game, and its save status.
		.Add("REFII_PHOTO_NOT_IN_COOP", "Photo Mode is not available in co-op.", "Le mode photo n'est pas disponible en coopération.",
			"Der Fotomodus ist im Koop-Modus nicht verfügbar.", "La modalità foto non è disponibile in cooperativa.",
			"El modo foto no está disponible en el modo cooperativo.", "Фоторежим недоступен в совместной игре.",
			"Tryb zdjęć jest niedostępny w trybie współpracy.", "Fotorežim není v kooperaci k dispozici.",
			"A fotómód kooperatív játékban nem érhető el.", "フォトモードは協力プレイ中は使用できません。",
			"협동 플레이 중에는 사진 모드를 사용할 수 없습니다.", "合作模式中無法使用拍照模式。")
		.Add("REFII_PHOTO_SAVED", "Photo saved", "Photo enregistrée", "Foto gespeichert", "Foto salvata", "Foto guardada",
			"Снимок сохранён", "Zdjęcie zapisane", "Fotografie uložena", "Fénykép mentve", "写真を保存しました", "사진을 저장했습니다",
			"相片已儲存")
		.Add("REFII_PHOTO_NOT_SAVED", "Photo could not be saved", "Impossible d'enregistrer la photo",
			"Foto konnte nicht gespeichert werden", "Impossibile salvare la foto", "No se pudo guardar la foto",
			"Не удалось сохранить снимок", "Nie udało się zapisać zdjęcia", "Fotografii se nepodařilo uložit",
			"A fényképet nem sikerült menteni", "写真を保存できませんでした", "사진을 저장할 수 없습니다", "無法儲存相片");

	/// <summary>Fable 2's own words: its PC rows, its co-op notices and mode row, its save limit.</summary>
	public static readonly Table Fable2 = new Table()
		.Add("REFII_F2_SAVE_QUIT_DESKTOP", "Save and Quit to Desktop", "Sauvegarder et quitter vers le bureau",
			"Speichern und zum Desktop beenden", "Salva ed esci al desktop", "Guardar y salir al escritorio",
			"Сохранить и выйти на рабочий стол", "Zapisz i wyjdź do pulpitu", "Uložit a ukončit na plochu",
			"Mentés és kilépés az asztalra", "セーブしてデスクトップに戻る", "저장하고 바탕 화면으로 끝내기",
			"儲存並結束返回桌面")
		.Add("REFII_F2_QUIT_DESKTOP_NO_SAVE", "Quit to Desktop and Don't Save",
			"Quitter vers le bureau sans sauvegarder", "Zum Desktop beenden, ohne zu speichern",
			"Esci al desktop senza salvare", "Salir al escritorio sin guardar", "Выйти на рабочий стол без сохранения",
			"Wyjdź do pulpitu i nie zapisuj", "Ukončit na plochu bez uložení", "Kilépés az asztalra mentés nélkül",
			"セーブせずにデスクトップに戻る", "저장하지 않고 바탕 화면으로 끝내기", "結束返回桌面且不儲存")
		.Add("REFII_F2_QUIT_GAME", "Quit Game", "Quitter le jeu", "Spiel beenden", "Esci dal gioco", "Salir del juego",
			"Выйти из игры", "Wyjdź z gry", "Ukončit hru", "Kilépés a játékból", "ゲームを終了", "게임 끝내기", "結束遊戲")
		.Add("REFII_F2_SAVE_QUIT_GAME", "Save and Quit Game", "Sauvegarder et quitter le jeu",
			"Speichern und Spiel beenden", "Salva ed esci dal gioco", "Guardar y salir del juego",
			"Сохранить и выйти из игры", "Zapisz i wyjdź z gry", "Uložit a ukončit hru", "Mentés és kilépés a játékból",
			"セーブしてゲームを終了", "저장하고 게임 끝내기", "儲存並結束遊戲")
		.Add("REFII_F2_QUIT_GAME_NO_SAVE", "Quit Game and Don't Save", "Quitter le jeu sans sauvegarder",
			"Spiel beenden, ohne zu speichern", "Esci dal gioco senza salvare", "Salir del juego sin guardar",
			"Выйти из игры без сохранения", "Wyjdź z gry i nie zapisuj", "Ukončit hru bez uložení",
			"Kilépés a játékból mentés nélkül", "セーブせずにゲームを終了", "저장하지 않고 게임 끝내기", "結束遊戲且不儲存")
		.Add("REFII_F2_KICK_CONFIRM", "Kick the other Hero out of your game (their own Hero is saved first)",
			"Expulser l'autre Héros de votre partie (son Héros est d'abord sauvegardé)",
			"Den anderen Helden aus deinem Spiel werfen (sein Held wird vorher gespeichert)",
			"Espelli l'altro Eroe dalla tua partita (prima viene salvato il suo Eroe)",
			"Expulsar al otro Héroe de tu partida (antes se guarda su Héroe)",
			"Выгнать другого Героя из вашей игры (сначала его Герой будет сохранён)",
			"Wyrzuć drugiego Bohatera z gry (najpierw zostanie zapisany jego Bohater)",
			"Vyhodit druhého Hrdinu ze hry (jeho Hrdina se nejdřív uloží)",
			"A másik Hős kidobása a játékodból (előbb az ő Hőse mentésre kerül)",
			"もう一人のヒーローをゲームから追い出す (先にそのヒーローがセーブされます)",
			"다른 영웅을 게임에서 내보냅니다 (그 영웅은 먼저 저장됩니다)",
			"將另一位英雄踢出您的遊戲 (會先儲存該英雄)")
		.Add("REFII_F2_MP_MY_GAME", "My game", "Ma partie", "Mein Spiel", "La mia partita", "Mi partida", "Моя игра",
			"Moja gra", "Moje hra", "Saját játék", "自分のゲーム", "내 게임", "我的遊戲")
		.Add("REFII_F2_MP_ADD_FRIEND", "Add a friend (paste code)", "Ajouter un ami (coller le code)",
			"Freund hinzufügen (Code einfügen)", "Aggiungi un amico (incolla il codice)",
			"Añadir un amigo (pegar código)", "Добавить друга (вставить код)", "Dodaj znajomego (wklej kod)",
			"Přidat přítele (vložit kód)", "Barát hozzáadása (kód beillesztése)", "フレンドを追加 (コードを貼り付け)",
			"친구 추가 (코드 붙여넣기)", "新增好友 (貼上代碼)")
		.Add("REFII_F2_MP_MY_CODE", "My friend code", "Mon code ami", "Mein Freundescode", "Il mio codice amico",
			"Mi código de amigo", "Мой код друга", "Mój kod znajomego", "Můj kód přítele", "Saját barátkód",
			"自分のフレンドコード", "내 친구 코드", "我的好友代碼")
		.Add("REFII_F2_DYNAMIC_SKY", "Dynamic Sky and Weather", "Ciel et météo dynamiques",
			"Dynamischer Himmel und Wetter", "Cielo e meteo dinamici", "Cielo y clima dinámicos",
			"Динамическое небо и погода", "Dynamiczne niebo i pogoda", "Dynamická obloha a počasí",
			"Dinamikus égbolt és időjárás", "ダイナミックな空と天候", "동적 하늘과 날씨", "動態天空與天氣")
		.Add("REFII_F2_COOP_LOCAL_JOINED", "Player Two has joined the game.", "Le joueur 2 a rejoint la partie.",
			"Spieler 2 ist dem Spiel beigetreten.", "Il giocatore 2 si è unito alla partita.",
			"El jugador 2 se ha unido a la partida.", "Игрок 2 присоединился к игре.", "Gracz 2 dołączył do gry.",
			"Hráč 2 se připojil ke hře.", "A 2-es játékos csatlakozott a játékhoz.", "プレイヤー 2 がゲームに参加しました。",
			"플레이어 2가 게임에 참가했습니다.", "玩家 2 已加入遊戲。")
		.Add("REFII_F2_COOP_LOCAL_LEFT", "Player Two has left the game.", "Le joueur 2 a quitté la partie.",
			"Spieler 2 hat das Spiel verlassen.", "Il giocatore 2 ha lasciato la partita.",
			"El jugador 2 ha abandonado la partida.", "Игрок 2 покинул игру.", "Gracz 2 opuścił grę.",
			"Hráč 2 opustil hru.", "A 2-es játékos kilépett a játékból.", "プレイヤー 2 がゲームから抜けました。",
			"플레이어 2가 게임에서 나갔습니다.", "玩家 2 已離開遊戲。")
		.Add("REFII_F2_COOP_ITEM_TO_PLAYER_ONE", "This quest item goes to Player One's Hero.",
			"Cet objet de quête revient au Héros du joueur 1.", "Dieser Questgegenstand geht an den Helden von Spieler 1.",
			"Questo oggetto della missione va all'Eroe del giocatore 1.", "Este objeto de misión es para el Héroe del jugador 1.",
			"Этот предмет задания достаётся Герою игрока 1.", "Ten przedmiot zadania trafia do Bohatera gracza 1.",
			"Tento úkolový předmět dostane Hrdina hráče 1.", "Ez a küldetéstárgy az 1-es játékos Hősét illeti.",
			"このクエストアイテムはプレイヤー 1 のヒーローのものになります。", "이 퀘스트 아이템은 플레이어 1의 영웅에게 갑니다.",
			"此任務物品歸玩家 1 的英雄所有。")
		.Add("REFII_F2_COOP_ITEM_OWN_COPY", "Your partner found this. You have your own.",
			"Votre partenaire l'a trouvé. Vous avez le vôtre.", "Dein Partner hat das gefunden. Du hast dein eigenes.",
			"L'ha trovato il tuo compagno. Tu hai il tuo.", "Lo ha encontrado tu compañero. Tú tienes el tuyo.",
			"Это нашёл ваш напарник. У вас есть свой экземпляр.", "Twój partner to znalazł. Ty masz własny egzemplarz.",
			"Tohle našel tvůj partner. Ty máš vlastní.", "Ezt a társad találta. Neked is megvan a sajátod.",
			"パートナーがこれを見つけました。あなたにも同じものがあります。", "파트너가 이것을 찾았습니다. 당신도 같은 것을 가집니다.",
			"這是您的夥伴找到的。您也有一份。")
		.Add("REFII_F2_COOP_JOB_BUSY", "Your partner is working. Only one Hero can work at a time.",
			"Votre partenaire travaille. Un seul Héros peut travailler à la fois.",
			"Dein Partner arbeitet gerade. Es kann immer nur ein Held arbeiten.",
			"Il tuo compagno sta lavorando. Può lavorare un solo Eroe alla volta.",
			"Tu compañero está trabajando. Solo un Héroe puede trabajar a la vez.",
			"Ваш напарник работает. Работать может только один Герой одновременно.",
			"Twój partner pracuje. Naraz może pracować tylko jeden Bohater.",
			"Tvůj partner pracuje. Pracovat může vždy jen jeden Hrdina.",
			"A társad dolgozik. Egyszerre csak egy Hős dolgozhat.",
			"パートナーが仕事中です。一度に働けるヒーローは 1 人だけです。",
			"파트너가 일하는 중입니다. 한 번에 한 영웅만 일할 수 있습니다.",
			"您的夥伴正在工作。一次只能有一位英雄工作。")
		.Add("REFII_F2_COOP_PROGRESSION", "Each Hero keeps their own gold and experience.",
			"Chaque Héros garde son or et son expérience.", "Jeder Held behält sein eigenes Gold und seine Erfahrung.",
			"Ogni Eroe tiene il proprio oro e la propria esperienza.", "Cada Héroe conserva su oro y su experiencia.",
			"Каждый Герой сохраняет своё золото и опыт.", "Każdy Bohater zachowuje własne złoto i doświadczenie.",
			"Každý Hrdina si ponechá své zlato a zkušenosti.", "Minden Hős megtartja a saját aranyát és tapasztalatát.",
			"ヒーローはそれぞれ自分のゴールドと経験値を持ち続けます。", "각 영웅은 자신의 골드와 경험치를 그대로 유지합니다.",
			"每位英雄都保有自己的金錢與經驗值。")
		.Add("REFII_F2_COOP_PRESS_START", "Press START on a second controller to join.",
			"Appuyez sur START sur une deuxième manette pour rejoindre la partie.",
			"Drücke START auf einem zweiten Controller, um beizutreten.",
			"Premi START su un secondo controller per unirti.", "Pulsa START en un segundo mando para unirte.",
			"Нажмите START на втором контроллере, чтобы присоединиться.", "Naciśnij START na drugim kontrolerze, aby dołączyć.",
			"Stiskni START na druhém ovladači a připoj se.", "Nyomd meg a START gombot egy második kontrolleren a csatlakozáshoz.",
			"2 台目のコントローラーで START を押すと参加できます。", "두 번째 컨트롤러의 START 버튼을 누르면 참가합니다.",
			"在第二個控制器上按 START 即可加入。")
		.Add("REFII_F2_GO_TO_PARTNER", "Go to Partner", "Rejoindre le partenaire", "Zum Partner", "Raggiungi il compagno",
			"Ir con el compañero", "К напарнику", "Do partnera", "K partnerovi", "A társhoz", "パートナーのもとへ",
			"파트너에게 이동", "前往夥伴身邊")
		.Add("REFII_F2_PARTNER_NOT_HERE", "Your partner is not here.", "Votre partenaire n'est pas ici.",
			"Dein Partner ist nicht hier.", "Il tuo compagno non è qui.", "Tu compañero no está aquí.",
			"Вашего напарника здесь нет.", "Twojego partnera tu nie ma.", "Tvůj partner tu není.", "A társad nincs itt.",
			"パートナーはここにいません。", "파트너가 이곳에 없습니다.", "您的夥伴不在這裡。")
		.Add("REFII_F2_PARTNER_NOT_NOW", "You cannot go to your partner right now.",
			"Vous ne pouvez pas rejoindre votre partenaire pour le moment.", "Du kannst gerade nicht zu deinem Partner.",
			"Ora non puoi raggiungere il tuo compagno.", "Ahora no puedes ir con tu compañero.",
			"Сейчас нельзя переместиться к напарнику.", "Nie możesz teraz przejść do partnera.",
			"Teď se k partnerovi nemůžeš přesunout.", "Most nem mehetsz a társadhoz.", "今はパートナーのもとへ行けません。",
			"지금은 파트너에게 이동할 수 없습니다.", "您現在無法前往夥伴身邊。")
		.Add("REFII_F2_COOP_HOST_JOINED", "{0} has joined your game.", "{0} a rejoint votre partie.",
			"{0} ist deinem Spiel beigetreten.", "{0} si è unito alla tua partita.", "{0} se ha unido a tu partida.",
			"{0} присоединяется к вашей игре.", "{0} dołącza do twojej gry.", "{0} se připojil k tvé hře.",
			"{0} csatlakozott a játékodhoz.", "{0} があなたのゲームに参加しました。", "{0} 님이 게임에 참가했습니다.",
			"{0} 已加入您的遊戲。")
		.Add("REFII_F2_COOP_PARTNER_JOINED", "Your co-op partner has joined your game.",
			"Votre partenaire de coopération a rejoint votre partie.", "Dein Koop-Partner ist deinem Spiel beigetreten.",
			"Il tuo compagno di cooperativa si è unito alla tua partita.", "Tu compañero cooperativo se ha unido a tu partida.",
			"Ваш напарник по совместной игре присоединился к игре.", "Partner w trybie współpracy dołączył do twojej gry.",
			"Tvůj spolupracující partner se připojil k tvé hře.", "A kooperatív játékostársad csatlakozott a játékodhoz.",
			"協力プレイのパートナーがあなたのゲームに参加しました。", "협동 게임 파트너가 게임에 참가했습니다.",
			"您的合作伙伴已加入您的遊戲。")
		.Add("REFII_F2_COOP_JOINED_HOST", "Successfully connected to {0}'s game!", "Connecté à la partie de {0} !",
			"Erfolgreich mit dem Spiel von {0} verbunden!", "Connesso alla partita di {0}!",
			"¡Conectado a la partida de {0}!", "Подключение к игре {0} выполнено!", "Połączono z grą gracza {0}!",
			"Připojení ke hře hráče {0} proběhlo úspěšně!", "Sikeresen csatlakoztál {0} játékához!",
			"{0} のゲームに接続しました！", "{0} 님의 게임에 연결되었습니다!", "已成功連線至 {0} 的遊戲！")
		.Add("REFII_F2_COOP_JOINED_PARTNER", "Successfully connected to your partner's game!",
			"Connecté à la partie de votre partenaire !", "Erfolgreich mit dem Spiel deines Partners verbunden!",
			"Connesso alla partita del tuo compagno!", "¡Conectado a la partida de tu compañero!",
			"Подключение к игре напарника выполнено!", "Połączono z grą partnera!",
			"Připojení ke hře partnera proběhlo úspěšně!", "Sikeresen csatlakoztál a társad játékához!",
			"パートナーのゲームに接続しました！", "파트너의 게임에 연결되었습니다!", "已成功連線至合作伙伴的遊戲！")
		.Add("REFII_F2_COOP_ROLE_HOST", "host", "hôte", "Host", "host", "anfitrión", "хост", "gospodarz", "hostitel",
			"házigazda", "ホスト", "호스트", "主持人")
		.Add("REFII_F2_COOP_ROLE_JOINER", "joiner", "invité", "Gast", "ospite", "invitado", "гость", "gość",
			"připojený hráč", "vendég", "参加者", "참가자", "加入者")
		.Add("REFII_F2_COOP_REFUSED_UNSTATED",
			"Co-op refused: the {0}'s Refii does not state its mods, so it is an older build.\n\nBoth players need the same Refii build.",
			"Coopération refusée : le Refii de l'autre joueur ({0}) n'indique pas ses mods, c'est donc une version plus ancienne.\n\nLes deux joueurs doivent utiliser la même version de Refii.",
			"Koop abgelehnt: Das Refii des anderen Spielers ({0}) gibt seine Mods nicht an, es ist also eine ältere Version.\n\nBeide Spieler brauchen dieselbe Refii-Version.",
			"Cooperativa rifiutata: il Refii dell'altro giocatore ({0}) non dichiara le sue mod, quindi è una versione precedente.\n\nEntrambi i giocatori devono avere la stessa versione di Refii.",
			"Cooperativo rechazado: el Refii del otro jugador ({0}) no indica sus mods, así que es una versión anterior.\n\nLos dos jugadores necesitan la misma versión de Refii.",
			"Совместная игра отклонена: Refii другого игрока ({0}) не сообщает свои моды, значит, это более старая версия.\n\nОбоим игрокам нужна одна и та же версия Refii.",
			"Współpraca odrzucona: Refii drugiego gracza ({0}) nie podaje swoich modów, więc jest to starsza wersja.\n\nObaj gracze potrzebują tej samej wersji Refii.",
			"Spolupráce odmítnuta: Refii druhého hráče ({0}) neuvádí své módy, jde tedy o starší verzi.\n\nOba hráči potřebují stejnou verzi Refii.",
			"Kooperatív játék elutasítva: a másik játékos ({0}) Refiije nem közli a modjait, tehát régebbi verzió.\n\nMindkét játékosnak ugyanaz a Refii-verzió kell.",
			"協力プレイを拒否しました: 相手 ({0}) の Refii が MOD を通知しないため、古いバージョンです。\n\n両方のプレイヤーに同じバージョンの Refii が必要です。",
			"협동 게임이 거부되었습니다: 상대({0})의 Refii가 모드를 알리지 않으므로 이전 버전입니다.\n\n두 플레이어 모두 같은 버전의 Refii가 필요합니다.",
			"合作遊戲遭拒：對方 ({0}) 的 Refii 未聲明其模組，因此是較舊的版本。\n\n兩位玩家需要使用相同版本的 Refii。")
		.Add("REFII_F2_COOP_REFUSED_OLD_JOINER",
			"Co-op refused: your mods and the joiner's differ, and the joiner's Refii is an older build that cannot take yours on.\n\n{0}.",
			"Coopération refusée : vos mods et ceux de l'invité diffèrent, et le Refii de l'invité est une version plus ancienne qui ne peut pas reprendre les vôtres.\n\n{0}.",
			"Koop abgelehnt: Deine Mods und die des Gastes unterscheiden sich, und das Refii des Gastes ist eine ältere Version, die deine nicht übernehmen kann.\n\n{0}.",
			"Cooperativa rifiutata: le tue mod e quelle dell'ospite sono diverse, e il Refii dell'ospite è una versione precedente che non può adottare le tue.\n\n{0}.",
			"Cooperativo rechazado: tus mods y los del invitado son distintos, y el Refii del invitado es una versión anterior que no puede adoptar los tuyos.\n\n{0}.",
			"Совместная игра отклонена: ваши моды и моды гостя различаются, а Refii гостя — более старая версия, которая не может принять ваши.\n\n{0}.",
			"Współpraca odrzucona: twoje mody i mody gościa się różnią, a Refii gościa to starsza wersja, która nie może przejąć twoich.\n\n{0}.",
			"Spolupráce odmítnuta: tvoje módy a módy připojeného hráče se liší a jeho Refii je starší verze, která ty tvoje nedokáže převzít.\n\n{0}.",
			"Kooperatív játék elutasítva: a te modjaid és a vendég modjai eltérnek, a vendég Refiije pedig régebbi verzió, amely nem tudja átvenni a tieidet.\n\n{0}.",
			"協力プレイを拒否しました: あなたの MOD と参加者の MOD が異なり、参加者の Refii は古いバージョンのため、あなたの MOD を引き継げません。\n\n{0}.",
			"협동 게임이 거부되었습니다: 내 모드와 참가자의 모드가 다르며, 참가자의 Refii는 이전 버전이라 내 모드를 받아들일 수 없습니다.\n\n{0}.",
			"合作遊戲遭拒：您的模組與加入者的不同，而且加入者的 Refii 是較舊的版本，無法採用您的模組。\n\n{0}.")
		.Add("REFII_F2_COOP_REFUSED_JOINER_DECLINED",
			"Co-op refused: the joiner declined to run your mods for this session.",
			"Coopération refusée : l'invité a refusé d'utiliser vos mods pour cette session.",
			"Koop abgelehnt: Der Gast hat es abgelehnt, deine Mods für diese Sitzung zu verwenden.",
			"Cooperativa rifiutata: l'ospite ha rifiutato di usare le tue mod per questa sessione.",
			"Cooperativo rechazado: el invitado ha rechazado usar tus mods en esta sesión.",
			"Совместная игра отклонена: гость отказался использовать ваши моды в этой сессии.",
			"Współpraca odrzucona: gość odmówił używania twoich modów w tej sesji.",
			"Spolupráce odmítnuta: připojený hráč odmítl používat tvoje módy v této relaci.",
			"Kooperatív játék elutasítva: a vendég nem vállalta, hogy ebben a munkamenetben a te modjaidat futtassa.",
			"協力プレイを拒否しました: 参加者がこのセッションであなたの MOD を使うことを拒否しました。",
			"협동 게임이 거부되었습니다: 참가자가 이번 세션에서 내 모드를 사용하기를 거절했습니다.",
			"合作遊戲遭拒：加入者拒絕在本次遊戲階段使用您的模組。")
		.Add("REFII_F2_COOP_REFUSED_JOINER_CANNOT", "Co-op refused: the joiner cannot run your mods.\n\n{0}.",
			"Coopération refusée : l'invité ne peut pas utiliser vos mods.\n\n{0}.",
			"Koop abgelehnt: Der Gast kann deine Mods nicht verwenden.\n\n{0}.",
			"Cooperativa rifiutata: l'ospite non può usare le tue mod.\n\n{0}.",
			"Cooperativo rechazado: el invitado no puede usar tus mods.\n\n{0}.",
			"Совместная игра отклонена: гость не может использовать ваши моды.\n\n{0}.",
			"Współpraca odrzucona: gość nie może używać twoich modów.\n\n{0}.",
			"Spolupráce odmítnuta: připojený hráč nemůže používat tvoje módy.\n\n{0}.",
			"Kooperatív játék elutasítva: a vendég nem tudja futtatni a modjaidat.\n\n{0}.",
			"協力プレイを拒否しました: 参加者はあなたの MOD を使えません。\n\n{0}.",
			"협동 게임이 거부되었습니다: 참가자가 내 모드를 사용할 수 없습니다.\n\n{0}.",
			"合作遊戲遭拒：加入者無法使用您的模組。\n\n{0}.")
		.Add("REFII_F2_COOP_REFUSED_JOINER_SLOW", "Co-op refused: the joiner's mod sync did not finish in {0} minutes.",
			"Coopération refusée : la synchronisation des mods de l'invité ne s'est pas terminée en {0} minutes.",
			"Koop abgelehnt: Die Mod-Synchronisierung des Gastes wurde nicht innerhalb von {0} Minuten abgeschlossen.",
			"Cooperativa rifiutata: la sincronizzazione delle mod dell'ospite non è terminata entro {0} minuti.",
			"Cooperativo rechazado: la sincronización de mods del invitado no ha terminado en {0} minutos.",
			"Совместная игра отклонена: синхронизация модов гостя не завершилась за {0} мин.",
			"Współpraca odrzucona: synchronizacja modów gościa nie zakończyła się w ciągu {0} min.",
			"Spolupráce odmítnuta: synchronizace módů připojeného hráče neskončila do {0} min.",
			"Kooperatív játék elutasítva: a vendég modszinkronizálása nem fejeződött be {0} perc alatt.",
			"協力プレイを拒否しました: 参加者の MOD 同期が {0} 分以内に完了しませんでした。",
			"협동 게임이 거부되었습니다: 참가자의 모드 동기화가 {0}분 안에 끝나지 않았습니다.",
			"合作遊戲遭拒：加入者的模組同步未在 {0} 分鐘內完成。")
		.Add("REFII_F2_COOP_REFUSED_HOST_BLOCKED",
			"Co-op refused: the host's mods cannot be taken on for this session.\n\n{0}.\n\nA hard mod must be installed and enabled on both machines before the join.",
			"Coopération refusée : les mods de l'hôte ne peuvent pas être repris pour cette session.\n\n{0}.\n\nUn hard mod doit être installé et activé sur les deux machines avant de rejoindre la partie.",
			"Koop abgelehnt: Die Mods des Hosts können für diese Sitzung nicht übernommen werden.\n\n{0}.\n\nEin Hard Mod muss vor dem Beitritt auf beiden Rechnern installiert und aktiviert sein.",
			"Cooperativa rifiutata: le mod dell'host non possono essere adottate per questa sessione.\n\n{0}.\n\nUna hard mod deve essere installata e attiva su entrambi i computer prima di unirsi.",
			"Cooperativo rechazado: los mods del anfitrión no se pueden adoptar en esta sesión.\n\n{0}.\n\nUn hard mod debe estar instalado y activado en los dos equipos antes de unirse.",
			"Совместная игра отклонена: моды хоста нельзя принять для этой сессии.\n\n{0}.\n\nHard mod должен быть установлен и включён на обоих компьютерах до присоединения.",
			"Współpraca odrzucona: modów gospodarza nie można przejąć na tę sesję.\n\n{0}.\n\nHard mod musi być zainstalowany i włączony na obu komputerach przed dołączeniem.",
			"Spolupráce odmítnuta: módy hostitele nelze pro tuto relaci převzít.\n\n{0}.\n\nHard mod musí být před připojením nainstalovaný a zapnutý na obou počítačích.",
			"Kooperatív játék elutasítva: a házigazda modjai nem vehetők át erre a munkamenetre.\n\n{0}.\n\nA hard modot a csatlakozás előtt mindkét gépen telepíteni kell és be kell kapcsolni.",
			"協力プレイを拒否しました: このセッションではホストの MOD を引き継げません。\n\n{0}.\n\nhard mod は、参加する前に両方のマシンにインストールして有効にしておく必要があります。",
			"협동 게임이 거부되었습니다: 이번 세션에서는 호스트의 모드를 받아들일 수 없습니다.\n\n{0}.\n\nhard mod는 참가하기 전에 두 컴퓨터 모두에 설치하고 사용하도록 설정해야 합니다.",
			"合作遊戲遭拒：本次遊戲階段無法採用主持人的模組。\n\n{0}.\n\nhard mod 必須在加入前於兩台電腦上安裝並啟用。")
		.Add("REFII_F2_COOP_REFUSED_YOU_DECLINED",
			"You declined the host's mods, so the session was left.\n\nJoin again to be asked again.",
			"Vous avez refusé les mods de l'hôte, la session a donc été quittée.\n\nRejoignez de nouveau la partie pour que la question vous soit reposée.",
			"Du hast die Mods des Hosts abgelehnt, daher wurde die Sitzung verlassen.\n\nTritt erneut bei, um noch einmal gefragt zu werden.",
			"Hai rifiutato le mod dell'host, quindi la sessione è stata abbandonata.\n\nUnisciti di nuovo per ricevere ancora la domanda.",
			"Has rechazado los mods del anfitrión, así que se ha abandonado la sesión.\n\nÚnete de nuevo para que se te vuelva a preguntar.",
			"Вы отказались от модов хоста, поэтому сессия покинута.\n\nПрисоединитесь снова, чтобы получить вопрос ещё раз.",
			"Odrzucono mody gospodarza, więc sesja została opuszczona.\n\nDołącz ponownie, aby pytanie pojawiło się jeszcze raz.",
			"Módy hostitele byly odmítnuty, takže relace byla opuštěna.\n\nPřipoj se znovu a otázka se zobrazí ještě jednou.",
			"Elutasítottad a házigazda modjait, ezért a munkamenet véget ért számodra.\n\nCsatlakozz újra, hogy ismét megkérdezzen.",
			"ホストの MOD を拒否したため、セッションから退出しました。\n\nもう一度参加すると、再度確認されます。",
			"호스트의 모드를 거절했으므로 세션에서 나왔습니다.\n\n다시 참가하면 다시 묻습니다.",
			"您拒絕了主持人的模組，因此已離開本次遊戲階段。\n\n再次加入即可重新選擇。")
		.Add("REFII_F2_COOP_REFUSED_SYNC_FAILED", "Co-op refused: the host's mods could not be taken on.\n\n{0}.",
			"Coopération refusée : les mods de l'hôte n'ont pas pu être repris.\n\n{0}.",
			"Koop abgelehnt: Die Mods des Hosts konnten nicht übernommen werden.\n\n{0}.",
			"Cooperativa rifiutata: non è stato possibile adottare le mod dell'host.\n\n{0}.",
			"Cooperativo rechazado: no se han podido adoptar los mods del anfitrión.\n\n{0}.",
			"Совместная игра отклонена: моды хоста не удалось принять.\n\n{0}.",
			"Współpraca odrzucona: nie udało się przejąć modów gospodarza.\n\n{0}.",
			"Spolupráce odmítnuta: módy hostitele se nepodařilo převzít.\n\n{0}.",
			"Kooperatív játék elutasítva: a házigazda modjait nem sikerült átvenni.\n\n{0}.",
			"協力プレイを拒否しました: ホストの MOD を引き継げませんでした。\n\n{0}.",
			"협동 게임이 거부되었습니다: 호스트의 모드를 받아들이지 못했습니다.\n\n{0}.",
			"合作遊戲遭拒：無法採用主持人的模組。\n\n{0}.")
		.Add("REFII_F2_COOP_MODS_PARTNER_RUNNING", "Your partner is running your mods.",
			"Votre partenaire utilise vos mods.", "Dein Partner verwendet deine Mods.",
			"Il tuo compagno sta usando le tue mod.", "Tu compañero está usando tus mods.",
			"Ваш напарник использует ваши моды.", "Partner używa twoich modów.", "Tvůj partner používá tvoje módy.",
			"A társad a te modjaidat futtatja.", "パートナーがあなたの MOD を使用しています。",
			"파트너가 내 모드를 사용하고 있습니다.", "您的合作伙伴正在使用您的模組。")
		.Add("REFII_F2_COOP_MODS_PARTNER_RECEIVING", "Your partner is receiving your mods.",
			"Votre partenaire reçoit vos mods.", "Dein Partner empfängt deine Mods.",
			"Il tuo compagno sta ricevendo le tue mod.", "Tu compañero está recibiendo tus mods.",
			"Ваш напарник получает ваши моды.", "Partner odbiera twoje mody.", "Tvůj partner přijímá tvoje módy.",
			"A társad éppen megkapja a modjaidat.", "パートナーがあなたの MOD を受信しています。",
			"파트너가 내 모드를 받고 있습니다.", "您的合作伙伴正在接收您的模組。")
		.Add("REFII_F2_COOP_MODS_SUSPENDED", "Your mods are suspended for this session.",
			"Vos mods sont suspendus pour cette session.", "Deine Mods sind für diese Sitzung ausgesetzt.",
			"Le tue mod sono sospese per questa sessione.", "Tus mods están suspendidos durante esta sesión.",
			"Ваши моды приостановлены на эту сессию.", "Twoje mody są zawieszone na tę sesję.",
			"Tvoje módy jsou pro tuto relaci pozastaveny.", "A modjaid erre a munkamenetre fel vannak függesztve.",
			"このセッションの間、あなたの MOD は停止されます。", "이번 세션 동안 내 모드는 일시 중지됩니다.",
			"您的模組在本次遊戲階段暫停使用。")
		.Add("REFII_F2_COOP_MODS_RUNNING_OF", "Running {0}'s mods for this session.",
			"Les mods de {0} sont utilisés pour cette session.", "Für diese Sitzung laufen die Mods von {0}.",
			"Per questa sessione sono in uso le mod di {0}.", "En esta sesión se usan los mods de {0}.",
			"В этой сессии используются моды игрока {0}.", "W tej sesji działają mody gracza {0}.",
			"V této relaci běží módy hráče {0}.", "Ebben a munkamenetben {0} modjai futnak.",
			"このセッションでは {0} の MOD を使用します。", "이번 세션에서는 {0} 님의 모드를 사용합니다.",
			"本次遊戲階段使用 {0} 的模組。")
		.Add("REFII_F2_COOP_MODS_RUNNING_HOST", "Running the host's mods for this session.",
			"Les mods de l'hôte sont utilisés pour cette session.", "Für diese Sitzung laufen die Mods des Hosts.",
			"Per questa sessione sono in uso le mod dell'host.", "En esta sesión se usan los mods del anfitrión.",
			"В этой сессии используются моды хоста.", "W tej sesji działają mody gospodarza.",
			"V této relaci běží módy hostitele.", "Ebben a munkamenetben a házigazda modjai futnak.",
			"このセッションではホストの MOD を使用します。", "이번 세션에서는 호스트의 모드를 사용합니다.",
			"本次遊戲階段使用主持人的模組。")
		.Add("REFII_F2_COOP_MODE_SHARED", "Shared Screen", "Écran partagé", "Geteilter Bildschirm", "Schermo condiviso",
			"Pantalla compartida", "Общий экран", "Wspólny ekran", "Sdílená obrazovka", "Közös képernyő", "共有画面",
			"공유 화면", "共用畫面")
		.Add("REFII_F2_COOP_MODE_SIDE", "Split Screen: Side by Side", "Écran scindé : côte à côte",
			"Geteilter Bildschirm: nebeneinander", "Schermo diviso: affiancato", "Pantalla dividida: lado a lado",
			"Разделённый экран: рядом", "Podzielony ekran: obok siebie", "Rozdělená obrazovka: vedle sebe",
			"Osztott képernyő: egymás mellett", "画面分割: 左右", "화면 분할: 좌우", "分割畫面：左右")
		.Add("REFII_F2_COOP_MODE_STACKED", "Split Screen: Top and Bottom", "Écran scindé : haut et bas",
			"Geteilter Bildschirm: oben und unten", "Schermo diviso: sopra e sotto", "Pantalla dividida: arriba y abajo",
			"Разделённый экран: сверху и снизу", "Podzielony ekran: góra i dół", "Rozdělená obrazovka: nahoře a dole",
			"Osztott képernyő: alul és felül", "画面分割: 上下", "화면 분할: 위아래", "分割畫面：上下")
		.Add("REFII_F2_COOP_MODE_HYBRID_SIDE", "Split When Apart: Side by Side", "Scission à distance : côte à côte",
			"Teilen bei Abstand: nebeneinander", "Dividi se lontani: affiancato", "Dividir al separarse: lado a lado",
			"Делить при удалении: рядом", "Dziel przy oddaleniu: obok siebie", "Dělit při vzdálení: vedle sebe",
			"Osztás távolodáskor: egymás mellett", "離れたら分割: 左右", "멀어지면 분할: 좌우", "分開時分割：左右")
		.Add("REFII_F2_COOP_MODE_HYBRID_STACKED", "Split When Apart: Top and Bottom", "Scission à distance : haut et bas",
			"Teilen bei Abstand: oben und unten", "Dividi se lontani: sopra e sotto", "Dividir al separarse: arriba y abajo",
			"Делить при удалении: сверху и снизу", "Dziel przy oddaleniu: góra i dół", "Dělit při vzdálení: nahoře a dole",
			"Osztás távolodáskor: alul és felül", "離れたら分割: 上下", "멀어지면 분할: 위아래", "分開時分割：上下")
		.Add("REFII_F2_SAVES_REPLACE_A_SAVE", "Replace a save", "Remplacer une sauvegarde", "Einen Spielstand ersetzen",
			"Sostituisci un salvataggio", "Sustituir una partida guardada", "Заменить сохранение", "Zastąp zapis",
			"Nahradit uloženou hru", "Mentés lecserélése", "セーブデータを置き換える", "저장 게임 교체", "取代存檔")
		.Add("REFII_F2_SAVES_REPLACE", "Replace", "Remplacer", "Ersetzen", "Sostituisci", "Sustituir", "Заменить",
			"Zastąp", "Nahradit", "Lecserélés", "置き換える", "교체", "取代")
		.Add("REFII_F2_SAVES_CHOOSE_ONE", "Choose a save to replace", "Choisissez une sauvegarde à remplacer",
			"Wähle einen Spielstand zum Ersetzen", "Scegli un salvataggio da sostituire",
			"Elige una partida guardada para sustituirla", "Выберите сохранение для замены", "Wybierz zapis do zastąpienia",
			"Vyber uloženou hru, kterou chceš nahradit", "Válaszd ki a lecserélendő mentést",
			"置き換えるセーブデータを選んでください", "교체할 저장 게임을 선택하십시오", "選擇要取代的存檔")
		.Add("REFII_F2_SAVES_CHOOSE_MANY", "Choose {0} saves to replace", "Choisissez {0} sauvegardes à remplacer",
			"Wähle {0} Spielstände zum Ersetzen", "Scegli {0} salvataggi da sostituire",
			"Elige {0} partidas guardadas para sustituirlas", "Выберите сохранения для замены: {0}",
			"Wybierz zapisy do zastąpienia: {0}", "Vyber uložené hry k nahrazení: {0}",
			"Válaszd ki a lecserélendő mentéseket: {0}", "置き換えるセーブデータを {0} 個選んでください",
			"교체할 저장 게임을 {0}개 선택하십시오", "選擇 {0} 個要取代的存檔")
		.Add("REFII_F2_SAVES_MORE_TO_CHOOSE", "{0} more to choose", "Encore {0} à choisir", "Noch {0} auszuwählen",
			"Ancora {0} da scegliere", "Faltan {0} por elegir", "Осталось выбрать: {0}", "Pozostało do wybrania: {0}",
			"Zbývá vybrat: {0}", "Még {0} választandó", "あと {0} 個選んでください", "{0}개 더 선택하십시오",
			"還要選擇 {0} 個")
		.Add("REFII_F2_SAVES_CHOSEN", "Chosen to replace", "Choisie pour être remplacée", "Zum Ersetzen gewählt",
			"Scelto per la sostituzione", "Elegida para sustituir", "Выбрано для замены", "Wybrany do zastąpienia",
			"Vybráno k nahrazení", "Lecserélésre kiválasztva", "置き換え対象", "교체 대상으로 선택됨", "已選擇取代")
		.Add("REFII_F2_SAVES_CONFIRM_ONE", "Replace {0}? It will be kept in Older saves.",
			"Remplacer {0} ? Elle sera conservée dans Anciennes sauvegardes.",
			"{0} ersetzen? Er wird unter Ältere Spielstände aufbewahrt.",
			"Sostituire {0}? Sarà conservato in Salvataggi precedenti.",
			"¿Sustituir {0}? Se conservará en Partidas anteriores.",
			"Заменить {0}? Оно будет храниться в папке «Старые сохранения».",
			"Zastąpić {0}? Zapis zostanie zachowany w folderze Starsze zapisy.",
			"Nahradit {0}? Uloží se do složky Starší uložené hry.",
			"Lecseréled: {0}? A Régebbi mentések között megmarad.",
			"{0} を置き換えますか？「古いセーブデータ」に保管されます。",
			"{0}을(를) 교체하시겠습니까? 이전 저장 게임에 보관됩니다.",
			"要取代 {0} 嗎？它會保留在「較舊的存檔」中。")
		.Add("REFII_F2_SAVES_CONFIRM_MANY", "Replace these saves? They will be kept in Older saves.\n{0}",
			"Remplacer ces sauvegardes ? Elles seront conservées dans Anciennes sauvegardes.\n{0}",
			"Diese Spielstände ersetzen? Sie werden unter Ältere Spielstände aufbewahrt.\n{0}",
			"Sostituire questi salvataggi? Saranno conservati in Salvataggi precedenti.\n{0}",
			"¿Sustituir estas partidas guardadas? Se conservarán en Partidas anteriores.\n{0}",
			"Заменить эти сохранения? Они будут храниться в папке «Старые сохранения».\n{0}",
			"Zastąpić te zapisy? Zostaną zachowane w folderze Starsze zapisy.\n{0}",
			"Nahradit tyto uložené hry? Uloží se do složky Starší uložené hry.\n{0}",
			"Lecseréled ezeket a mentéseket? A Régebbi mentések között megmaradnak.\n{0}",
			"これらのセーブデータを置き換えますか？「古いセーブデータ」に保管されます。\n{0}",
			"이 저장 게임들을 교체하시겠습니까? 이전 저장 게임에 보관됩니다.\n{0}",
			"要取代這些存檔嗎？它們會保留在「較舊的存檔」中。\n{0}")
		.Add("REFII_F2_SAVES_SET_ASIDE_FAILED", "The save could not be set aside, so no new game was started:\n{0}",
			"La sauvegarde n'a pas pu être mise de côté ; aucune nouvelle partie n'a été lancée :\n{0}",
			"Der Spielstand konnte nicht beiseitegelegt werden, daher wurde kein neues Spiel gestartet:\n{0}",
			"Impossibile mettere da parte il salvataggio, quindi non è stata avviata una nuova partita:\n{0}",
			"No se pudo apartar la partida guardada, así que no se ha empezado una partida nueva:\n{0}",
			"Не удалось отложить сохранение, поэтому новая игра не начата:\n{0}",
			"Nie udało się odłożyć zapisu, więc nowa gra nie została rozpoczęta:\n{0}",
			"Uloženou hru nebylo možné odložit, nová hra proto nezačala:\n{0}",
			"A mentést nem sikerült félretenni, ezért nem indult új játék:\n{0}",
			"セーブデータを移動できなかったため、新しいゲームは開始されませんでした:\n{0}",
			"저장 게임을 옮길 수 없어서 새 게임을 시작하지 않았습니다:\n{0}",
			"無法移開存檔，因此未開始新遊戲：\n{0}")
		.Add("REFII_F2_CARD_JOIN",
			"Join {0}'s game?\n\nJoining leaves this one, and anything you have not saved is lost.",
			"Rejoindre la partie de {0} ?\n\nVous quitterez celle-ci et tout ce qui n'a pas été sauvegardé sera perdu.",
			"Dem Spiel von {0} beitreten?\n\nDu verlässt damit dieses Spiel, und alles nicht Gespeicherte geht verloren.",
			"Unirti alla partita di {0}?\n\nLascerai questa partita e tutto ciò che non hai salvato andrà perso.",
			"¿Unirte a la partida de {0}?\n\nSaldrás de esta y se perderá todo lo que no hayas guardado.",
			"Присоединиться к игре {0}?\n\nВы покинете эту игру, и всё несохранённое будет потеряно.",
			"Dołączyć do gry gracza {0}?\n\nOpuścisz tę grę, a wszystko, czego nie zapisano, przepadnie.",
			"Připojit se ke hře hráče {0}?\n\nTuto hru opustíš a vše neuložené bude ztraceno.",
			"Csatlakozol {0} játékához?\n\nEzt a játékot elhagyod, és minden, amit nem mentettél, elvész.",
			"{0} のゲームに参加しますか？\n\nこのゲームを終了し、セーブしていない内容は失われます。",
			"{0} 님의 게임에 참가하시겠습니까?\n\n이 게임에서 나가게 되며 저장하지 않은 내용은 사라집니다.",
			"要加入 {0} 的遊戲嗎？\n\n您將離開目前的遊戲，尚未儲存的進度將會遺失。")
		.Add("REFII_F2_CARD_INVITE",
			"{0} is not hosting a game. Invite them to join yours?",
			"{0} n'héberge pas de partie. L'inviter à rejoindre la vôtre ?",
			"{0} leitet kein Spiel. Zu deinem Spiel einladen?",
			"{0} non sta ospitando una partita. Vuoi invitarlo nella tua?",
			"{0} no está alojando una partida. ¿Quieres invitarle a la tuya?",
			"{0} не ведёт игру. Пригласить в вашу игру?",
			"{0} nie prowadzi gry. Zaprosić do twojej gry?",
			"{0} nehostuje žádnou hru. Pozvat do tvé hry?",
			"{0} nem vezet játékot. Meghívod a sajátodba?",
			"{0} はゲームをホストしていません。あなたのゲームに招待しますか？",
			"{0} 님은 게임을 호스트하고 있지 않습니다. 내 게임에 초대하시겠습니까?",
			"{0} 並未主持遊戲。要邀請對方加入您的遊戲嗎？")
		.Add("REFII_F2_CARD_PARTNER",
			"{0} is already playing in your game.",
			"{0} joue déjà dans votre partie.",
			"{0} spielt bereits in deinem Spiel.",
			"{0} sta già giocando nella tua partita.",
			"{0} ya está jugando en tu partida.",
			"{0} уже играет в вашей игре.",
			"{0} już gra w twojej grze.",
			"{0} už hraje ve tvé hře.",
			"{0} már a játékodban játszik.",
			"{0} はすでにあなたのゲームに参加しています。",
			"{0} 님은 이미 내 게임에서 플레이하고 있습니다.",
			"{0} 已在您的遊戲中。")
		.Add("REFII_F2_CARD_ACHIEVEMENTS",
			"Their hero: {0} of {1} achievements\nTheir profile: {2} of {1}",
			"Son héros : {0} succès sur {1}\nSon profil : {2} sur {1}",
			"Sein Held: {0} von {1} Erfolgen\nSein Profil: {2} von {1}",
			"Il suo eroe: {0} obiettivi su {1}\nIl suo profilo: {2} su {1}",
			"Su héroe: {0} de {1} logros\nSu perfil: {2} de {1}",
			"Его герой: {0} из {1} достижений\nЕго профиль: {2} из {1}",
			"Jego bohater: {0} z {1} osiągnięć\nJego profil: {2} z {1}",
			"Jeho hrdina: {0} z {1} úspěchů\nJeho profil: {2} z {1}",
			"Hőse: {0} / {1} teljesítmény\nProfilja: {2} / {1}",
			"相手のヒーロー: 実績 {1}個中{0}個\n相手のプロフィール: {1}中{2}",
			"상대 영웅: 업적 {1}개 중 {0}개\n상대 프로필: {1} 중 {2}",
			"對方的英雄：成就 {0}/{1}\n對方的設定檔：{2}/{1}")
		.Add("REFII_F2_CARD_NOTHING",
			"{0} is not hosting a game you can join right now.",
			"{0} n'héberge aucune partie que vous puissiez rejoindre pour le moment.",
			"{0} leitet gerade kein Spiel, dem du beitreten kannst.",
			"{0} non sta ospitando una partita a cui puoi unirti in questo momento.",
			"{0} no está alojando ninguna partida a la que puedas unirte ahora.",
			"{0} сейчас не ведёт игру, к которой можно присоединиться.",
			"{0} nie prowadzi teraz gry, do której możesz dołączyć.",
			"{0} teď nehostuje hru, ke které se můžeš připojit.",
			"{0} most nem vezet olyan játékot, amelyhez csatlakozhatsz.",
			"{0} は現在、参加できるゲームをホストしていません。",
			"{0} 님은 지금 참가할 수 있는 게임을 호스트하고 있지 않습니다.",
			"{0} 目前沒有主持您可加入的遊戲。")
		.Add("REFII_F2_CARD_UNREACHABLE",
			"That player cannot be reached right now.",
			"Ce joueur est injoignable pour le moment.",
			"Dieser Spieler ist gerade nicht erreichbar.",
			"Questo giocatore non è raggiungibile in questo momento.",
			"No se puede contactar con ese jugador ahora.",
			"С этим игроком сейчас нет связи.",
			"Z tym graczem nie można się teraz połączyć.",
			"Tohoto hráče teď nelze zastihnout.",
			"Ez a játékos most nem érhető el.",
			"現在、このプレイヤーには接続できません。",
			"지금은 해당 플레이어에게 연결할 수 없습니다.",
			"目前無法聯繫該玩家。")
		.Add("REFII_F2_CARD_JOIN_GAME",
			"Join Game",
			"Rejoindre la partie",
			"Spiel beitreten",
			"Unisciti alla partita",
			"Unirse a la partida",
			"Присоединиться к игре",
			"Dołącz do gry",
			"Připojit se ke hře",
			"Csatlakozás a játékhoz",
			"ゲームに参加",
			"게임 참가",
			"加入遊戲")
		.Add("REFII_F2_CARD_INVITE_TO_GAME",
			"Invite to Game",
			"Inviter dans la partie",
			"Zum Spiel einladen",
			"Invita alla partita",
			"Invitar a la partida",
			"Пригласить в игру",
			"Zaproś do gry",
			"Pozvat do hry",
			"Meghívás a játékba",
			"ゲームに招待",
			"게임에 초대",
			"邀請加入遊戲")
		.Add("REFII_F2_CARD_JOINING",
			"Joining {0}'s game. It loads when the host answers.",
			"Connexion à la partie de {0}. Elle se chargera quand l'hôte aura répondu.",
			"Beitritt zum Spiel von {0}. Es wird geladen, sobald der Host antwortet.",
			"Accesso alla partita di {0}. Verrà caricata quando l'host risponderà.",
			"Uniéndote a la partida de {0}. Se cargará cuando el anfitrión responda.",
			"Подключение к игре {0}. Она загрузится, когда хост ответит.",
			"Dołączanie do gry gracza {0}. Wczyta się, gdy gospodarz odpowie.",
			"Připojování ke hře hráče {0}. Načte se, až hostitel odpoví.",
			"Csatlakozás {0} játékához. Akkor töltődik be, amikor a házigazda válaszol.",
			"{0} のゲームに参加しています。ホストが応答するとロードされます。",
			"{0} 님의 게임에 참가하는 중입니다. 호스트가 응답하면 불러옵니다.",
			"正在加入 {0} 的遊戲。主持人回應後即會載入。")
		.Add("REFII_F2_CARD_INVITED",
			"Invitation sent to {0}.",
			"Invitation envoyée à {0}.",
			"Einladung an {0} gesendet.",
			"Invito inviato a {0}.",
			"Invitación enviada a {0}.",
			"Приглашение отправлено игроку {0}.",
			"Wysłano zaproszenie do gracza {0}.",
			"Pozvánka odeslána hráči {0}.",
			"Meghívó elküldve: {0}.",
			"{0} に招待を送信しました。",
			"{0} 님에게 초대를 보냈습니다.",
			"已向 {0} 送出邀請。")
		.Add("REFII_F2_CARD_NOT_INVITED",
			"{0} could not be invited right now.",
			"Impossible d'inviter {0} pour le moment.",
			"{0} konnte gerade nicht eingeladen werden.",
			"Impossibile invitare {0} in questo momento.",
			"No se ha podido invitar a {0} ahora.",
			"Сейчас не удалось пригласить игрока {0}.",
			"Nie udało się teraz zaprosić gracza {0}.",
			"Hráče {0} teď nebylo možné pozvat.",
			"{0} most nem hívható meg.",
			"現在、{0} を招待できませんでした。",
			"지금은 {0} 님을 초대할 수 없습니다.",
			"目前無法邀請 {0}。")
		.Add("REFII_F2_JOIN_ASK",
			"{0} would like to join your game. Do you accept?",
			"{0} souhaite rejoindre votre partie. Acceptez-vous ?",
			"{0} möchte deinem Spiel beitreten. Nimmst du an?",
			"{0} vorrebbe unirsi alla tua partita. Accetti?",
			"{0} quiere unirse a tu partida. ¿Aceptas?",
			"{0} хочет присоединиться к вашей игре. Принять?",
			"{0} chce dołączyć do twojej gry. Zgadzasz się?",
			"{0} se chce připojit k tvé hře. Přijímáš?",
			"{0} csatlakozna a játékodhoz. Elfogadod?",
			"{0} があなたのゲームへの参加を希望しています。承認しますか？",
			"{0} 님이 게임 참가를 요청했습니다. 수락하시겠습니까?",
			"{0} 想加入您的遊戲。您接受嗎？")
		.Add("REFII_F2_JOIN_ASK_LAPSED",
			"That request could not be answered; it may have lapsed.",
			"Impossible de répondre à cette demande ; elle a peut-être expiré.",
			"Diese Anfrage konnte nicht beantwortet werden; möglicherweise ist sie abgelaufen.",
			"Impossibile rispondere a questa richiesta; potrebbe essere scaduta.",
			"No se ha podido responder a esa solicitud; puede que haya caducado.",
			"Не удалось ответить на этот запрос; возможно, он истёк.",
			"Nie udało się odpowiedzieć na tę prośbę; mogła wygasnąć.",
			"Na tuto žádost nebylo možné odpovědět; možná vypršela.",
			"Erre a kérésre nem sikerült válaszolni; lehet, hogy lejárt.",
			"このリクエストに応答できませんでした。期限が切れた可能性があります。",
			"이 요청에 응답할 수 없습니다. 만료되었을 수 있습니다.",
			"無法回應該請求；它可能已經失效。")
		.Add("REFII_F2_JOIN_ASK_INVITED",
			"Invitation sent through Discord. They join when they accept it.",
			"Invitation envoyée via Discord. Le joueur rejoindra la partie dès qu'il l'aura acceptée.",
			"Einladung über Discord gesendet. Der Beitritt erfolgt, sobald sie angenommen wird.",
			"Invito inviato tramite Discord. Il giocatore si unirà quando lo accetterà.",
			"Invitación enviada por Discord. Se unirá cuando la acepte.",
			"Приглашение отправлено через Discord. Игрок присоединится, когда примет его.",
			"Zaproszenie wysłano przez Discord. Gracz dołączy, gdy je przyjmie.",
			"Pozvánka odeslána přes Discord. Hráč se připojí, až ji přijme.",
			"A meghívó elküldve a Discordon. A játékos akkor csatlakozik, amikor elfogadja.",
			"Discord で招待を送信しました。相手が承認すると参加します。",
			"Discord로 초대를 보냈습니다. 상대가 수락하면 참가합니다.",
			"已透過 Discord 送出邀請。對方接受後即會加入。")
		// The rumble switch's page under the Controls fold (Engine_UiVibrationOptions): its title and its one row.
		.Add("REFII_F2_VIBRATION_TITLE", "Controller Vibration", "Vibrations de la manette", "Controller-Vibration",
			"Vibrazione del controller", "Vibración del mando", "Вибрация контроллера", "Wibracje kontrolera",
			"Vibrace ovladače", "Kontroller rezgése", "コントローラーの振動", "컨트롤러 진동", "控制器震動")
		.Add("REFII_F2_VIBRATION_ROW", "Controller vibration", "Vibrations de la manette", "Controller-Vibration",
			"Vibrazione del controller", "Vibración del mando", "Вибрация контроллера", "Wibracje kontrolera",
			"Vibrace ovladače", "Kontroller rezgése", "コントローラーの振動", "컨트롤러 진동", "控制器震動")
		// The world map's Properties rows (Engine_UiPropertySource): partnerships, repairs, a property's page and
		// its notices. The Marriage row is the game's own TEXT_TUTORIAL_MENU_MARRIAGE_NAME.
		.Add("REFII_F2_PROPERTY_BUSINESS", "Business Partnership", "Partenariat commercial", "Geschäftspartnerschaft",
			"Società d'affari", "Sociedad comercial", "Деловое партнёрство", "Spółka handlowa", "Obchodní partnerství",
			"Üzleti társulás", "ビジネスパートナーシップ", "사업 동업", "事業合夥")
		.Add("REFII_F2_PROPERTY_END", "End Partnership", "Mettre fin au partenariat", "Partnerschaft beenden",
			"Sciogli la società", "Disolver la sociedad", "Расторгнуть партнёрство", "Zakończ spółkę", "Ukončit partnerství",
			"Társulás megszüntetése", "パートナーシップを解消", "동업 해지", "結束合夥")
		.Add("REFII_F2_PROPERTY_DIVORCE", "Divorce", "Divorcer", "Scheidung", "Divorzia", "Divorciarse", "Развод",
			"Rozwód", "Rozvod", "Válás", "離婚", "이혼", "離婚")
		.Add("REFII_F2_PROPERTY_REPAIR_ALL", "Repair All", "Tout réparer", "Alle reparieren", "Ripara tutto",
			"Repararlo todo", "Отремонтировать всё", "Napraw wszystko", "Opravit vše", "Összes javítása", "すべて修理",
			"모두 수리", "全部修理")
		.Add("REFII_F2_PROPERTY_A_PROPERTY", "A property", "Une propriété", "Ein Grundstück", "Una proprietà",
			"Una propiedad", "Недвижимость", "Nieruchomość", "Nemovitost", "Egy ingatlan", "物件", "부동산", "一處房產")
		.Add("REFII_F2_PROPERTY_ONE_OF_YOURS", "one of your properties", "l'une de vos propriétés",
			"eines deiner Grundstücke", "una delle tue proprietà", "una de tus propiedades", "одна из ваших построек",
			"jedna z twoich nieruchomości", "jedna z tvých nemovitostí", "az egyik ingatlanod", "あなたの物件の 1 つ",
			"보유 부동산 중 하나", "您的一處房產")
		.Add("REFII_F2_PROPERTY_REPAIR_ASK", "Do you want to fully repair {0}? It will cost {1} gold.",
			"Voulez-vous réparer entièrement {0} ? Cela coûtera {1} pièces d'or.",
			"Möchtest du {0} vollständig reparieren? Das kostet {1} Gold.",
			"Vuoi riparare completamente {0}? Costerà {1} monete d'oro.",
			"¿Quieres reparar por completo {0}? Costará {1} de oro.",
			"Полностью отремонтировать: {0}? Это будет стоить {1} зол.",
			"Czy chcesz w pełni naprawić: {0}? Będzie to kosztować {1} szt. złota.",
			"Chceš úplně opravit: {0}? Bude to stát {1} zlaťáků.",
			"Teljesen megjavítod ezt: {0}? {1} aranyba kerül.",
			"{0} を完全に修理しますか？ {1} ゴールドかかります。",
			"{0}을(를) 완전히 수리하시겠습니까? {1}골드가 듭니다.",
			"要完全修理 {0} 嗎？需要 {1} 枚金幣。")
		.Add("REFII_F2_PROPERTY_REPAIR_ALL_ASK",
			"Do you want to fully repair all {0} of your properties? It will cost {1} gold. If you cannot pay it all, the cheapest are repaired first.",
			"Voulez-vous réparer entièrement vos {0} propriétés ? Cela coûtera {1} pièces d'or. Si vous ne pouvez pas tout payer, les moins chères sont réparées en premier.",
			"Möchtest du alle {0} deiner Grundstücke vollständig reparieren? Das kostet {1} Gold. Reicht dein Gold nicht für alle, werden die günstigsten zuerst repariert.",
			"Vuoi riparare completamente tutte le tue proprietà ({0})? Costerà {1} monete d'oro. Se non puoi pagare tutto, vengono riparate prima le più economiche.",
			"¿Quieres reparar por completo tus {0} propiedades? Costará {1} de oro. Si no puedes pagarlo todo, se reparan primero las más baratas.",
			"Полностью отремонтировать все ваши постройки ({0})? Это будет стоить {1} зол. Если денег не хватит на всё, сначала ремонтируются самые дешёвые.",
			"Czy chcesz w pełni naprawić wszystkie swoje nieruchomości ({0})? Będzie to kosztować {1} szt. złota. Jeśli nie stać cię na wszystko, najpierw naprawiane są najtańsze.",
			"Chceš úplně opravit všechny své nemovitosti ({0})? Bude to stát {1} zlaťáků. Pokud nezaplatíš vše, opraví se nejdřív ty nejlevnější.",
			"Teljesen megjavítod mind a(z) {0} ingatlanodat? {1} aranyba kerül. Ha nem tudod mindet kifizetni, előbb a legolcsóbbakat javítják meg.",
			"所有の物件 {0} 件をすべて完全に修理しますか？ {1} ゴールドかかります。全額払えない場合は、安いものから修理されます。",
			"보유한 부동산 {0}곳을 모두 완전히 수리하시겠습니까? {1}골드가 듭니다. 전액을 낼 수 없으면 가장 저렴한 곳부터 수리합니다.",
			"要完全修理您的全部 {0} 處房產嗎？需要 {1} 枚金幣。若無法全額支付，會先修理最便宜的房產。")
		.Add("REFII_F2_PROPERTY_NEED_RING", "You need a wedding ring to propose.",
			"Il vous faut une alliance pour faire votre demande.", "Für einen Antrag brauchst du einen Ehering.",
			"Ti serve un anello nuziale per fare la proposta.", "Necesitas un anillo de boda para pedir matrimonio.",
			"Чтобы сделать предложение, нужно обручальное кольцо.", "Aby się oświadczyć, potrzebujesz obrączki.",
			"K nabídce k sňatku potřebuješ snubní prsten.", "A leánykéréshez jegygyűrű kell.",
			"プロポーズするには結婚指輪が必要です。", "청혼하려면 결혼반지가 필요합니다.", "您需要結婚戒指才能求婚。")
		.Add("REFII_F2_PROPERTY_NEED_HOME", "You need a home to marry in. One of you must own a house.",
			"Il vous faut un foyer où vous marier. L'un de vous doit posséder une maison.",
			"Ihr braucht ein Zuhause, um zu heiraten. Einer von euch muss ein Haus besitzen.",
			"Vi serve una casa in cui sposarvi. Uno di voi deve possedere una casa.",
			"Necesitáis un hogar para casaros. Uno de los dos debe tener una casa.",
			"Для свадьбы нужен дом. Один из вас должен владеть домом.",
			"Do ślubu potrzebny jest dom. Jedno z was musi mieć dom.",
			"Ke svatbě potřebujete domov. Jeden z vás musí vlastnit dům.",
			"Az esküvőhöz otthon kell. Egyikőtöknek házzal kell rendelkeznie.",
			"結婚するには家が必要です。どちらかが家を所有している必要があります。",
			"결혼하려면 집이 필요합니다. 두 사람 중 한 명이 집을 소유해야 합니다.",
			"您需要一個家才能結婚。你們其中一人必須擁有房屋。")
		.Add("REFII_F2_PROPERTY_PROPOSE_ASK", "Ask your partner to marry you? You will give them your ring if they accept.",
			"Demander à votre partenaire de vous épouser ? Vous lui donnerez votre alliance s'il accepte.",
			"Deinem Partner einen Heiratsantrag machen? Nimmt er an, gibst du ihm deinen Ring.",
			"Chiedere al tuo compagno di sposarti? Se accetta, gli darai il tuo anello.",
			"¿Pedirle matrimonio a tu compañero? Si acepta, le darás tu anillo.",
			"Сделать напарнику предложение? Если он согласится, вы отдадите ему кольцо.",
			"Oświadczyć się partnerowi? Jeśli się zgodzi, dasz mu swoją obrączkę.",
			"Požádat partnera o ruku? Pokud přijme, dáš mu svůj prsten.",
			"Megkéred a társad kezét? Ha igent mond, odaadod neki a gyűrűdet.",
			"パートナーにプロポーズしますか？ 承諾されると指輪を渡します。",
			"파트너에게 청혼하시겠습니까? 상대가 수락하면 반지를 줍니다.",
			"要向您的夥伴求婚嗎？若對方接受，您會把戒指交給對方。")
		.Add("REFII_F2_PROPERTY_BUSINESS_ASK",
			"Offer your partner a business partnership? You will share every property either of you buys from now on, and its rent.",
			"Proposer un partenariat commercial à votre partenaire ? Vous partagerez désormais chaque propriété que l'un de vous achètera, ainsi que son loyer.",
			"Deinem Partner eine Geschäftspartnerschaft anbieten? Ab jetzt teilt ihr jedes Grundstück, das einer von euch kauft, und seine Miete.",
			"Proporre una società d'affari al tuo compagno? D'ora in poi condividerete ogni proprietà acquistata da uno di voi e il suo affitto.",
			"¿Ofrecerle una sociedad comercial a tu compañero? A partir de ahora compartiréis cada propiedad que compre cualquiera de los dos, y su alquiler.",
			"Предложить напарнику деловое партнёрство? С этого момента вы будете делить каждую постройку, купленную любым из вас, и арендную плату за неё.",
			"Zaproponować partnerowi spółkę handlową? Od teraz będziecie dzielić każdą nieruchomość kupioną przez któreś z was oraz czynsz z niej.",
			"Nabídnout partnerovi obchodní partnerství? Od teď budete sdílet každou nemovitost, kterou kdokoli z vás koupí, i nájem z ní.",
			"Üzleti társulást ajánlasz a társadnak? Mostantól minden ingatlanon és a bérleti díján osztoztok, amelyet bármelyikőtök megvesz.",
			"パートナーにビジネスパートナーシップを申し出ますか？ 今後どちらかが購入した物件とその賃料はすべて共有になります。",
			"파트너에게 사업 동업을 제안하시겠습니까? 앞으로 두 사람 중 누가 구입한 부동산이든 그 임대료와 함께 공유합니다.",
			"要向您的夥伴提議事業合夥嗎？從現在起，你們任一方購買的每處房產及其租金都將共享。")
		.Add("REFII_F2_PROPERTY_DIVORCE_ASK", "Divorce your partner? You will no longer share property.",
			"Divorcer de votre partenaire ? Vous ne partagerez plus vos propriétés.",
			"Dich von deinem Partner scheiden lassen? Ihr teilt dann keine Grundstücke mehr.",
			"Divorziare dal tuo compagno? Non condividerete più le proprietà.",
			"¿Divorciarte de tu compañero? Dejaréis de compartir propiedades.",
			"Развестись с напарником? Вы больше не будете делить имущество.",
			"Rozwieść się z partnerem? Nie będziecie już dzielić nieruchomości.",
			"Rozvést se s partnerem? Už nebudete sdílet nemovitosti.",
			"Elválsz a társadtól? Többé nem osztoztok az ingatlanokon.",
			"パートナーと離婚しますか？ 物件は共有されなくなります。",
			"파트너와 이혼하시겠습니까? 더 이상 부동산을 공유하지 않습니다.",
			"要與您的夥伴離婚嗎？你們將不再共享房產。")
		.Add("REFII_F2_PROPERTY_END_ASK", "End your business partnership? You will no longer share property.",
			"Mettre fin à votre partenariat commercial ? Vous ne partagerez plus vos propriétés.",
			"Eure Geschäftspartnerschaft beenden? Ihr teilt dann keine Grundstücke mehr.",
			"Sciogliere la vostra società d'affari? Non condividerete più le proprietà.",
			"¿Disolver vuestra sociedad comercial? Dejaréis de compartir propiedades.",
			"Расторгнуть деловое партнёрство? Вы больше не будете делить имущество.",
			"Zakończyć spółkę handlową? Nie będziecie już dzielić nieruchomości.",
			"Ukončit obchodní partnerství? Už nebudete sdílet nemovitosti.",
			"Megszünteted az üzleti társulást? Többé nem osztoztok az ingatlanokon.",
			"ビジネスパートナーシップを解消しますか？ 物件は共有されなくなります。",
			"사업 동업을 해지하시겠습니까? 더 이상 부동산을 공유하지 않습니다.",
			"要結束事業合夥嗎？你們將不再共享房產。")
		.Add("REFII_F2_PROPERTY_DIVORCED", "You are divorced.", "Vous êtes divorcé.", "Du bist geschieden.",
			"Hai divorziato.", "Te has divorciado.", "Вы развелись.", "Rozwiodłeś się.", "Jsi rozvedený.", "Elváltál.",
			"離婚しました。", "이혼했습니다.", "您已離婚。")
		.Add("REFII_F2_PROPERTY_ENDED", "Your business partnership has ended.",
			"Votre partenariat commercial a pris fin.", "Eure Geschäftspartnerschaft ist beendet.",
			"La vostra società d'affari è sciolta.", "Vuestra sociedad comercial se ha disuelto.",
			"Деловое партнёрство расторгнуто.", "Spółka handlowa została zakończona.", "Obchodní partnerství skončilo.",
			"Az üzleti társulás megszűnt.", "ビジネスパートナーシップは解消されました。", "사업 동업이 해지되었습니다.",
			"事業合夥已結束。")
		.Add("REFII_F2_PROPERTY_PROPOSE_PAGE",
			"Marry your co-op partner. You need a wedding ring, which you give them when they accept, and a home of either of yours to marry in.<br><br>Your marital home becomes yours together, and from then on you share every property either of you buys: its rent and its sale are split half and half.",
			"Épousez votre partenaire de coopération. Il vous faut une alliance, que vous lui donnez s'il accepte, et une maison appartenant à l'un de vous pour vous marier.<br><br>Votre foyer conjugal vous appartient alors à tous les deux, et vous partagez ensuite chaque propriété que l'un de vous achète : son loyer et sa vente sont partagés moitié-moitié.",
			"Heirate deinen Koop-Partner. Du brauchst einen Ehering, den du ihm gibst, wenn er annimmt, und ein Haus eines von euch, um darin zu heiraten.<br><br>Euer Ehehaus gehört dann euch beiden, und ab dann teilt ihr jedes Grundstück, das einer von euch kauft: Miete und Verkaufserlös werden halbiert.",
			"Sposa il tuo compagno di cooperativa. Ti serve un anello nuziale, che gli darai quando accetta, e una casa di uno di voi in cui sposarvi.<br><br>La vostra casa coniugale diventa di entrambi e da quel momento condividete ogni proprietà acquistata da uno di voi: affitto e vendita vengono divisi a metà.",
			"Cásate con tu compañero cooperativo. Necesitas un anillo de boda, que le darás cuando acepte, y una casa de cualquiera de los dos para casaros.<br><br>Vuestro hogar conyugal pasa a ser de los dos, y desde entonces compartís cada propiedad que compre cualquiera: su alquiler y su venta se reparten a medias.",
			"Вступите в брак с напарником по совместной игре. Нужно обручальное кольцо, которое вы отдадите, если он согласится, и дом одного из вас для свадьбы.<br><br>Семейный дом становится общим, и с этого момента вы делите каждую постройку, купленную любым из вас: аренда и выручка от продажи делятся пополам.",
			"Poślub partnera w trybie współpracy. Potrzebujesz obrączki, którą dajesz mu, gdy się zgodzi, oraz domu jednego z was, w którym weźmiecie ślub.<br><br>Wasz dom małżeński staje się wspólny, a od tej chwili dzielicie każdą nieruchomość kupioną przez któreś z was: czynsz i zysk ze sprzedaży są dzielone po połowie.",
			"Vezmi si svého spolupracujícího partnera. Potřebuješ snubní prsten, který mu dáš, až přijme, a dům jednoho z vás, kde se vezmete.<br><br>Váš manželský domov pak patří vám oběma a od té chvíle sdílíte každou nemovitost, kterou kdokoli z vás koupí: nájem i výnos z prodeje se dělí napůl.",
			"Házasodj össze a kooperatív játékostársaddal. Kell hozzá egy jegygyűrű, amelyet odaadsz neki, ha igent mond, és bármelyikőtök háza, ahol összeházasodhattok.<br><br>A közös otthon mindkettőtöké lesz, és onnantól minden ingatlanon osztoztok, amelyet bármelyikőtök megvesz: a bérleti díj és az eladási ár felesben oszlik meg.",
			"協力プレイのパートナーと結婚します。承諾されたときに渡す結婚指輪と、結婚するためのどちらかの家が必要です。<br><br>夫婦の家は二人のものになり、それ以降どちらかが購入した物件はすべて共有になります。賃料と売却額は半分ずつ分けられます。",
			"협동 게임 파트너와 결혼합니다. 상대가 수락하면 줄 결혼반지와, 결혼할 두 사람 중 한 명의 집이 필요합니다.<br><br>부부의 집은 두 사람의 공동 소유가 되며, 그 후로 두 사람 중 누가 구입한 부동산이든 공유합니다. 임대료와 매각 대금은 절반씩 나눕니다.",
			"與您的合作夥伴結婚。您需要一枚結婚戒指 (對方接受時交給對方)，以及你們其中一人的房屋作為結婚之處。<br><br>婚姻住所將由兩人共有，此後你們任一方購買的每處房產都將共享：租金與售價各分一半。")
		.Add("REFII_F2_PROPERTY_BUSINESS_PAGE",
			"Go into business with your co-op partner. It costs nothing.<br><br>From then on you share every property either of you buys: its rent and its sale are split half and half. A partner who is away is paid their share when they return.",
			"Associez-vous à votre partenaire de coopération. Cela ne coûte rien.<br><br>Vous partagez ensuite chaque propriété que l'un de vous achète : son loyer et sa vente sont partagés moitié-moitié. Un partenaire absent reçoit sa part à son retour.",
			"Gründe ein Geschäft mit deinem Koop-Partner. Das kostet nichts.<br><br>Ab dann teilt ihr jedes Grundstück, das einer von euch kauft: Miete und Verkaufserlös werden halbiert. Ein abwesender Partner erhält seinen Anteil, wenn er zurückkehrt.",
			"Mettiti in affari con il tuo compagno di cooperativa. Non costa nulla.<br><br>Da quel momento condividete ogni proprietà acquistata da uno di voi: affitto e vendita vengono divisi a metà. Un compagno assente riceve la sua parte quando ritorna.",
			"Asóciate con tu compañero cooperativo. No cuesta nada.<br><br>Desde entonces compartís cada propiedad que compre cualquiera: su alquiler y su venta se reparten a medias. Un compañero ausente recibe su parte cuando vuelve.",
			"Начните общее дело с напарником по совместной игре. Это бесплатно.<br><br>С этого момента вы делите каждую постройку, купленную любым из вас: аренда и выручка от продажи делятся пополам. Отсутствующий напарник получит свою долю, когда вернётся.",
			"Załóż spółkę z partnerem w trybie współpracy. To nic nie kosztuje.<br><br>Od tej chwili dzielicie każdą nieruchomość kupioną przez któreś z was: czynsz i zysk ze sprzedaży są dzielone po połowie. Nieobecny partner dostaje swoją część po powrocie.",
			"Začni podnikat se svým spolupracujícím partnerem. Nic to nestojí.<br><br>Od té chvíle sdílíte každou nemovitost, kterou kdokoli z vás koupí: nájem i výnos z prodeje se dělí napůl. Nepřítomný partner dostane svůj podíl, až se vrátí.",
			"Lépj üzleti társulásra a kooperatív játékostársaddal. Nem kerül semmibe.<br><br>Onnantól minden ingatlanon osztoztok, amelyet bármelyikőtök megvesz: a bérleti díj és az eladási ár felesben oszlik meg. A távollévő társ a visszatérésekor kapja meg a részét.",
			"協力プレイのパートナーとビジネスを始めます。費用はかかりません。<br><br>それ以降どちらかが購入した物件はすべて共有になります。賃料と売却額は半分ずつ分けられます。不在のパートナーには、戻ったときに取り分が支払われます。",
			"협동 게임 파트너와 동업을 시작합니다. 비용은 들지 않습니다.<br><br>그 후로 두 사람 중 누가 구입한 부동산이든 공유합니다. 임대료와 매각 대금은 절반씩 나눕니다. 자리를 비운 파트너는 돌아왔을 때 자기 몫을 받습니다.",
			"與您的合作夥伴合夥經營，不需任何費用。<br><br>此後你們任一方購買的每處房產都將共享：租金與售價各分一半。不在場的夥伴會在回來時收到應得的份額。")
		.Add("REFII_F2_PROPERTY_DIVORCE_PAGE",
			"End your marriage to your co-op partner. You keep what you own, but no longer share what either of you buys from then on.",
			"Mettez fin à votre mariage avec votre partenaire de coopération. Vous gardez ce que vous possédez, mais ne partagez plus ce que l'un de vous achètera ensuite.",
			"Beende deine Ehe mit deinem Koop-Partner. Du behältst, was dir gehört, aber ihr teilt nicht mehr, was einer von euch danach kauft.",
			"Metti fine al tuo matrimonio con il compagno di cooperativa. Tieni ciò che possiedi, ma non condividete più ciò che uno di voi acquisterà in seguito.",
			"Pon fin a tu matrimonio con tu compañero cooperativo. Conservas lo que tienes, pero dejáis de compartir lo que compre cualquiera a partir de entonces.",
			"Расторгните брак с напарником по совместной игре. Ваше имущество остаётся при вас, но купленное после этого больше не будет общим.",
			"Zakończ małżeństwo z partnerem w trybie współpracy. Zachowujesz to, co masz, ale nie dzielicie już tego, co któreś z was kupi później.",
			"Ukonči manželství se svým spolupracujícím partnerem. Ponecháš si, co vlastníš, ale to, co kdokoli z vás koupí potom, už sdílet nebudete.",
			"Vess véget a házasságodnak a kooperatív játékostársaddal. Megtartod, ami a tiéd, de onnantól nem osztoztok azon, amit bármelyikőtök vesz.",
			"協力プレイのパートナーとの結婚を解消します。所有しているものはそのままですが、それ以降に購入したものは共有されなくなります。",
			"협동 게임 파트너와의 결혼을 끝냅니다. 소유한 것은 그대로 유지되지만, 그 후로 구입하는 것은 더 이상 공유하지 않습니다.",
			"結束您與合作夥伴的婚姻。您保有自己擁有的一切，但此後任一方購買的東西將不再共享。")
		.Add("REFII_F2_PROPERTY_END_PAGE",
			"End your business partnership. You keep what you own, but no longer share what either of you buys from then on.",
			"Mettez fin à votre partenariat commercial. Vous gardez ce que vous possédez, mais ne partagez plus ce que l'un de vous achètera ensuite.",
			"Beende eure Geschäftspartnerschaft. Du behältst, was dir gehört, aber ihr teilt nicht mehr, was einer von euch danach kauft.",
			"Sciogli la vostra società d'affari. Tieni ciò che possiedi, ma non condividete più ciò che uno di voi acquisterà in seguito.",
			"Disuelve vuestra sociedad comercial. Conservas lo que tienes, pero dejáis de compartir lo que compre cualquiera a partir de entonces.",
			"Расторгните деловое партнёрство. Ваше имущество остаётся при вас, но купленное после этого больше не будет общим.",
			"Zakończ spółkę handlową. Zachowujesz to, co masz, ale nie dzielicie już tego, co któreś z was kupi później.",
			"Ukonči obchodní partnerství. Ponecháš si, co vlastníš, ale to, co kdokoli z vás koupí potom, už sdílet nebudete.",
			"Szüntesd meg az üzleti társulást. Megtartod, ami a tiéd, de onnantól nem osztoztok azon, amit bármelyikőtök vesz.",
			"ビジネスパートナーシップを解消します。所有しているものはそのままですが、それ以降に購入したものは共有されなくなります。",
			"사업 동업을 해지합니다. 소유한 것은 그대로 유지되지만, 그 후로 구입하는 것은 더 이상 공유하지 않습니다.",
			"結束事業合夥。您保有自己擁有的一切，但此後任一方購買的東西將不再共享。")
		.Add("REFII_F2_PROPERTY_NOTHING_TO_REPAIR", "Repair all — nothing needs repairing",
			"Tout réparer — rien n'a besoin de réparation", "Alle reparieren — nichts muss repariert werden",
			"Ripara tutto — non c'è nulla da riparare", "Repararlo todo — no hay nada que reparar",
			"Отремонтировать всё — ремонтировать нечего", "Napraw wszystko — nic nie wymaga naprawy",
			"Opravit vše — nic nepotřebuje opravu", "Összes javítása — semmit sem kell javítani",
			"すべて修理 — 修理が必要なものはありません", "모두 수리 — 수리할 곳이 없습니다", "全部修理 — 沒有需要修理的房產")
		.Add("REFII_F2_PROPERTY_REPAIR_ALL_PAGE", "Total {0} — press A to repair them all, cheapest first while your gold lasts.",
			"Total {0} — appuyez sur A pour tout réparer, des moins chères aux plus chères, tant que votre or suffit.",
			"Gesamt {0} — drücke A, um alle zu reparieren, die günstigsten zuerst, solange dein Gold reicht.",
			"Totale {0} — premi A per ripararle tutte, a partire dalle più economiche, finché basta l'oro.",
			"Total {0} — pulsa A para repararlas todas, empezando por las más baratas, mientras te dure el oro.",
			"Итого {0} — нажмите A, чтобы отремонтировать всё, начиная с самых дешёвых, пока хватает золота.",
			"Razem {0} — naciśnij A, aby naprawić wszystko, zaczynając od najtańszych, dopóki starczy złota.",
			"Celkem {0} — stiskni A a oprav vše, od nejlevnějších, dokud ti vystačí zlaťáky.",
			"Összesen {0} — nyomd meg az A gombot, hogy mindet megjavítsd, a legolcsóbbakkal kezdve, amíg az aranyad tart.",
			"合計 {0} — A を押すと、ゴールドが続く限り安いものからすべて修理します。",
			"합계 {0} — A를 누르면 골드가 남아 있는 동안 가장 저렴한 곳부터 모두 수리합니다.",
			"總計 {0} — 按 A 鍵即可在金幣足夠時由最便宜的開始全部修理。")
		.Add("REFII_F2_PROPERTY_VALUE", "Value {0}", "Valeur {0}", "Wert {0}", "Valore {0}", "Valor {0}",
			"Стоимость {0}", "Wartość {0}", "Hodnota {0}", "Érték {0}", "価値 {0}", "가치 {0}", "價值 {0}")
		.Add("REFII_F2_PROPERTY_BOUGHT_FOR", "Bought for {0}", "Achetée pour {0}", "Gekauft für {0}",
			"Acquistata per {0}", "Comprada por {0}", "Куплено за {0}", "Kupiono za {0}", "Koupeno za {0}",
			"Vételár {0}", "購入価格 {0}", "구입가 {0}", "購入價格 {0}")
		.Add("REFII_F2_PROPERTY_MARITAL", "Your marital home", "Votre foyer conjugal", "Euer Ehehaus",
			"La vostra casa coniugale", "Vuestro hogar conyugal", "Ваш семейный дом", "Wasz dom małżeński",
			"Váš manželský domov", "A közös otthonotok", "夫婦の家", "부부의 집", "婚姻住所")
		.Add("REFII_F2_PROPERTY_RENTED", "Rented out", "Louée", "Vermietet", "Affittata", "Alquilada", "Сдаётся в аренду",
			"Wynajęty", "Pronajato", "Bérbe adva", "賃貸中", "임대 중", "出租中")
		.Add("REFII_F2_PROPERTY_NOT_RENTED", "Not rented out", "Non louée", "Nicht vermietet", "Non affittata",
			"No alquilada", "Не сдаётся в аренду", "Niewynajęty", "Nepronajato", "Nincs bérbe adva", "賃貸していません",
			"임대하지 않음", "未出租")
		.Add("REFII_F2_PROPERTY_SHARED", "Shared with your partner: its rent and sale are split half and half.",
			"Partagée avec votre partenaire : son loyer et sa vente sont partagés moitié-moitié.",
			"Mit deinem Partner geteilt: Miete und Verkaufserlös werden halbiert.",
			"Condivisa con il tuo compagno: affitto e vendita vengono divisi a metà.",
			"Compartida con tu compañero: su alquiler y su venta se reparten a medias.",
			"Общая с напарником: аренда и выручка от продажи делятся пополам.",
			"Wspólna z partnerem: czynsz i zysk ze sprzedaży są dzielone po połowie.",
			"Sdíleno s partnerem: nájem i výnos z prodeje se dělí napůl.",
			"Közös a társaddal: a bérleti díj és az eladási ár felesben oszlik meg.",
			"パートナーと共有: 賃料と売却額は半分ずつ分けられます。",
			"파트너와 공유: 임대료와 매각 대금은 절반씩 나눕니다.",
			"與您的夥伴共享：租金與售價各分一半。")
		.Add("REFII_F2_PROPERTY_CONDITION", "Condition {0}", "État {0}", "Zustand {0}", "Condizioni {0}", "Estado {0}",
			"Состояние {0}", "Stan {0}", "Stav {0}", "Állapot {0}", "状態 {0}", "상태 {0}", "狀態 {0}")
		.Add("REFII_F2_PROPERTY_FULL_REPAIR", "Full repair {0} — press A to repair.",
			"Réparation complète {0} — appuyez sur A pour réparer.", "Vollständige Reparatur {0} — drücke A zum Reparieren.",
			"Riparazione completa {0} — premi A per riparare.", "Reparación completa {0} — pulsa A para reparar.",
			"Полный ремонт {0} — нажмите A для ремонта.", "Pełna naprawa {0} — naciśnij A, aby naprawić.",
			"Úplná oprava {0} — stiskni A a oprav.", "Teljes javítás {0} — nyomd meg az A gombot a javításhoz.",
			"完全修理 {0} — A で修理します。", "완전 수리 {0} — A를 눌러 수리합니다.", "完全修理 {0} — 按 A 鍵修理。")
		.Add("REFII_F2_PROPERTY_NO_RENT", "Your tenants have stopped paying rent until it is repaired.",
			"Vos locataires ont cessé de payer le loyer jusqu'à sa réparation.",
			"Deine Mieter zahlen keine Miete mehr, bis es repariert ist.",
			"I tuoi inquilini hanno smesso di pagare l'affitto finché non verrà riparata.",
			"Tus inquilinos han dejado de pagar el alquiler hasta que se repare.",
			"Жильцы перестали платить аренду до ремонта.",
			"Najemcy przestali płacić czynsz do czasu naprawy.",
			"Tví nájemníci přestali platit nájem, dokud se to neopraví.",
			"A bérlőid nem fizetnek bérleti díjat, amíg meg nem javítják.",
			"修理されるまで、住人は賃料の支払いを止めています。",
			"수리될 때까지 임차인이 임대료 지불을 중단했습니다.",
			"在修理完成前，房客已停止支付租金。")
		.Add("REFII_F2_PROPERTY_WEARS", "Each rent collection wears it down; tenants stop paying at 0%.",
			"Chaque perception du loyer l'use ; les locataires cessent de payer à 0 %.",
			"Jede Mieteinnahme nutzt es ab; bei 0 % zahlen die Mieter nicht mehr.",
			"Ogni riscossione dell'affitto la consuma; a 0% gli inquilini smettono di pagare.",
			"Cada cobro del alquiler la desgasta; los inquilinos dejan de pagar al 0 %.",
			"Каждый сбор аренды изнашивает постройку; при 0% жильцы перестают платить.",
			"Każdy pobór czynszu ją zużywa; przy 0% najemcy przestają płacić.",
			"Každý výběr nájmu ji opotřebí; při 0 % nájemníci přestanou platit.",
			"Minden bérbeszedés koptatja; 0%-nál a bérlők nem fizetnek tovább.",
			"賃料を受け取るたびに劣化し、0% になると住人は支払いを止めます。",
			"임대료를 받을 때마다 낡아지며, 0%가 되면 임차인이 지불을 멈춥니다.",
			"每次收租都會使其損耗；降至 0% 時房客將停止付租。")
		.Add("REFII_F2_PROPERTY_NO_GOLD_ANY", "You don't have enough gold to repair any of your properties.",
			"Vous n'avez pas assez d'or pour réparer l'une de vos propriétés.",
			"Du hast nicht genug Gold, um eines deiner Grundstücke zu reparieren.",
			"Non hai abbastanza oro per riparare nessuna delle tue proprietà.",
			"No tienes oro suficiente para reparar ninguna de tus propiedades.",
			"Вам не хватает золота на ремонт хотя бы одной постройки.",
			"Nie masz dość złota, by naprawić którąkolwiek z nieruchomości.",
			"Nemáš dost zlaťáků na opravu žádné ze svých nemovitostí.",
			"Nincs elég aranyad egyik ingatlanod megjavításához sem.",
			"どの物件を修理するにもゴールドが足りません。",
			"부동산을 수리할 골드가 부족합니다.",
			"您的金幣不足以修理任何房產。")
		.Add("REFII_F2_PROPERTY_REPAIRED_ONE", "Repaired 1 property for {0} gold.",
			"1 propriété réparée pour {0} pièces d'or.", "1 Grundstück für {0} Gold repariert.",
			"1 proprietà riparata per {0} monete d'oro.", "1 propiedad reparada por {0} de oro.",
			"Отремонтирована 1 постройка за {0} зол.", "Naprawiono 1 nieruchomość za {0} szt. złota.",
			"Opravena 1 nemovitost za {0} zlaťáků.", "1 ingatlan megjavítva {0} aranyért.",
			"物件を 1 件修理しました ({0} ゴールド)。", "부동산 1곳을 {0}골드에 수리했습니다.",
			"已修理 1 處房產，花費 {0} 枚金幣。")
		.Add("REFII_F2_PROPERTY_REPAIRED_MANY", "Repaired {0} properties for {1} gold.",
			"{0} propriétés réparées pour {1} pièces d'or.", "{0} Grundstücke für {1} Gold repariert.",
			"{0} proprietà riparate per {1} monete d'oro.", "{0} propiedades reparadas por {1} de oro.",
			"Отремонтировано построек: {0}, за {1} зол.", "Naprawiono nieruchomości: {0}, za {1} szt. złota.",
			"Opraveno nemovitostí: {0}, za {1} zlaťáků.", "{0} ingatlan megjavítva {1} aranyért.",
			"物件を {0} 件修理しました ({1} ゴールド)。", "부동산 {0}곳을 {1}골드에 수리했습니다.",
			"已修理 {0} 處房產，花費 {1} 枚金幣。")
		.Add("REFII_F2_PROPERTY_NOT_ENOUGH_FOR_OTHERS", "You didn't have enough gold for the other {0}.",
			"Vous n'aviez pas assez d'or pour les {0} autres.", "Für die übrigen {0} hat dein Gold nicht gereicht.",
			"Non avevi abbastanza oro per le altre {0}.", "No tenías oro suficiente para las otras {0}.",
			"На остальные ({0}) золота не хватило.", "Na pozostałe ({0}) zabrakło złota.",
			"Na zbývající ({0}) ti nevystačily zlaťáky.", "A többi {0} ingatlanra nem volt elég aranyad.",
			"残りの {0} 件にはゴールドが足りませんでした。", "나머지 {0}곳을 수리할 골드가 부족했습니다.",
			"其餘 {0} 處的金幣不足。")
		.Add("REFII_F2_PROPERTY_TENANTS_REFUSE",
			"Your tenants in {0} are refusing to pay rent because the house has fallen into disrepair. You can repair houses via the map.",
			"Vos locataires de {0} refusent de payer le loyer car la maison est délabrée. Vous pouvez réparer les maisons depuis la carte.",
			"Deine Mieter in {0} weigern sich, Miete zu zahlen, weil das Haus verfallen ist. Du kannst Häuser über die Karte reparieren.",
			"I tuoi inquilini di {0} si rifiutano di pagare l'affitto perché la casa è in rovina. Puoi riparare le case dalla mappa.",
			"Tus inquilinos de {0} se niegan a pagar el alquiler porque la casa está en mal estado. Puedes reparar las casas desde el mapa.",
			"Жильцы в постройке {0} отказываются платить аренду, потому что дом обветшал. Дома можно ремонтировать через карту.",
			"Najemcy w nieruchomości {0} odmawiają płacenia czynszu, bo dom popadł w ruinę. Domy możesz naprawiać na mapie.",
			"Tví nájemníci v nemovitosti {0} odmítají platit nájem, protože dům chátrá. Domy můžeš opravovat přes mapu.",
			"A bérlőid itt: {0} nem fizetnek bérleti díjat, mert a ház leromlott. A házakat a térképen javíthatod meg.",
			"{0} の住人は、家が荒れ果てたため賃料の支払いを拒んでいます。家はマップから修理できます。",
			"{0}의 임차인이 집이 낡아 임대료 지불을 거부하고 있습니다. 집은 지도에서 수리할 수 있습니다.",
			"{0} 的房客因房屋失修而拒絕支付租金。您可以透過地圖修理房屋。")
		.Add("REFII_F2_PROPERTY_REPAIRED", "{0} has been fully repaired.", "{0} a été entièrement réparée.",
			"{0} wurde vollständig repariert.", "{0} è stata riparata completamente.", "{0} se ha reparado por completo.",
			"Постройка {0} полностью отремонтирована.", "Nieruchomość {0} została w pełni naprawiona.",
			"Nemovitost {0} je úplně opravená.", "{0} teljesen meg lett javítva.", "{0} の修理が完了しました。",
			"{0}이(가) 완전히 수리되었습니다.", "{0} 已完全修理。")
		.Add("REFII_F2_PROPERTY_NO_GOLD", "You don't have enough gold to repair this house.",
			"Vous n'avez pas assez d'or pour réparer cette maison.", "Du hast nicht genug Gold, um dieses Haus zu reparieren.",
			"Non hai abbastanza oro per riparare questa casa.", "No tienes oro suficiente para reparar esta casa.",
			"Вам не хватает золота на ремонт этого дома.", "Nie masz dość złota, by naprawić ten dom.",
			"Nemáš dost zlaťáků na opravu tohoto domu.", "Nincs elég aranyad a ház megjavításához.",
			"この家を修理するにはゴールドが足りません。", "이 집을 수리할 골드가 부족합니다.", "您的金幣不足以修理這棟房屋。")
		.Add("REFII_F2_PROPERTY_AWAY_SHARE",
			"While you were away, your share of the rent and sales from your shared properties came to {0} gold.",
			"Pendant votre absence, votre part des loyers et des ventes de vos propriétés partagées s'est élevée à {0} pièces d'or.",
			"Während deiner Abwesenheit betrug dein Anteil an Mieten und Verkäufen eurer geteilten Grundstücke {0} Gold.",
			"Durante la tua assenza, la tua parte di affitti e vendite delle proprietà condivise è stata di {0} monete d'oro.",
			"Mientras estabas fuera, tu parte de los alquileres y las ventas de vuestras propiedades compartidas ha sido de {0} de oro.",
			"Пока вас не было, ваша доля аренды и продаж общих построек составила {0} зол.",
			"Podczas twojej nieobecności twoja część czynszów i sprzedaży wspólnych nieruchomości wyniosła {0} szt. złota.",
			"Zatímco jsi byl pryč, tvůj podíl z nájmů a prodejů sdílených nemovitostí činil {0} zlaťáků.",
			"Amíg távol voltál, a közös ingatlanok bérleti díjából és eladásaiból a részed {0} arany lett.",
			"不在の間に、共有物件の賃料と売却によるあなたの取り分は {0} ゴールドになりました。",
			"자리를 비운 동안 공유 부동산의 임대료와 매각 대금 중 내 몫은 {0}골드였습니다.",
			"您不在期間，共享房產的租金與售價中您應得的份額為 {0} 枚金幣。")
		.Add("REFII_F2_PROPERTY_SALE_HALF", "Half of the sale, {0} gold, goes to your partner.",
			"La moitié de la vente, soit {0} pièces d'or, revient à votre partenaire.",
			"Die Hälfte des Verkaufserlöses, {0} Gold, geht an deinen Partner.",
			"Metà della vendita, {0} monete d'oro, va al tuo compagno.",
			"La mitad de la venta, {0} de oro, es para tu compañero.",
			"Половина выручки, {0} зол., достаётся напарнику.",
			"Połowa zysku ze sprzedaży, {0} szt. złota, trafia do partnera.",
			"Polovina výnosu z prodeje, {0} zlaťáků, připadne tvému partnerovi.",
			"Az eladási ár fele, {0} arany, a társadé.",
			"売却額の半分、{0} ゴールドはパートナーのものになります。",
			"매각 대금의 절반인 {0}골드는 파트너에게 갑니다.",
			"售價的一半 ({0} 枚金幣) 歸您的夥伴所有。")
		.Add("REFII_F2_PROPERTY_NOW_SHARE", "You and your partner now share {0}.",
			"Vous partagez désormais {0} avec votre partenaire.", "Du und dein Partner teilt jetzt {0}.",
			"Ora tu e il tuo compagno condividete {0}.", "Ahora tu compañero y tú compartís {0}.",
			"Теперь вы с напарником делите: {0}.", "Teraz dzielisz z partnerem: {0}.",
			"Teď s partnerem sdílíte: {0}.", "Mostantól a társaddal közösen birtokoljátok ezt: {0}.",
			"{0} はあなたとパートナーの共有になりました。", "이제 {0}을(를) 파트너와 공유합니다.",
			"您與夥伴現在共享 {0}。")
		// The partner's consent box (GameUiCoopConsent): the questions, and the answers told to the asker.
		.Add("REFII_F2_CONSENT_SLEEP_SIX_HOURS", "Your partner wants to sleep for six hours. Is that all right?",
			"Votre partenaire veut dormir six heures. Êtes-vous d'accord ?",
			"Dein Partner möchte sechs Stunden schlafen. Ist das in Ordnung?",
			"Il tuo compagno vuole dormire sei ore. Va bene?",
			"Tu compañero quiere dormir seis horas. ¿Te parece bien?",
			"Напарник хочет поспать шесть часов. Вы не против?",
			"Twój partner chce spać sześć godzin. Zgadzasz się?",
			"Tvůj partner chce spát šest hodin. Souhlasíš?",
			"A társad hat órát szeretne aludni. Rendben van?",
			"パートナーが 6 時間眠ろうとしています。よろしいですか？",
			"파트너가 6시간 동안 자려고 합니다. 괜찮으십니까?",
			"您的夥伴想睡六個小時。可以嗎？")
		.Add("REFII_F2_CONSENT_SLEEP_TWELVE_HOURS", "Your partner wants to sleep for twelve hours. Is that all right?",
			"Votre partenaire veut dormir douze heures. Êtes-vous d'accord ?",
			"Dein Partner möchte zwölf Stunden schlafen. Ist das in Ordnung?",
			"Il tuo compagno vuole dormire dodici ore. Va bene?",
			"Tu compañero quiere dormir doce horas. ¿Te parece bien?",
			"Напарник хочет поспать двенадцать часов. Вы не против?",
			"Twój partner chce spać dwanaście godzin. Zgadzasz się?",
			"Tvůj partner chce spát dvanáct hodin. Souhlasíš?",
			"A társad tizenkét órát szeretne aludni. Rendben van?",
			"パートナーが 12 時間眠ろうとしています。よろしいですか？",
			"파트너가 12시간 동안 자려고 합니다. 괜찮으십니까?",
			"您的夥伴想睡十二個小時。可以嗎？")
		.Add("REFII_F2_CONSENT_SLEEP_DAY", "Your partner wants to sleep for a day. Is that all right?",
			"Votre partenaire veut dormir une journée. Êtes-vous d'accord ?",
			"Dein Partner möchte einen Tag lang schlafen. Ist das in Ordnung?",
			"Il tuo compagno vuole dormire un giorno. Va bene?",
			"Tu compañero quiere dormir un día. ¿Te parece bien?",
			"Напарник хочет проспать сутки. Вы не против?",
			"Twój partner chce spać przez dzień. Zgadzasz się?",
			"Tvůj partner chce spát celý den. Souhlasíš?",
			"A társad egy napig szeretne aludni. Rendben van?",
			"パートナーが 1 日眠ろうとしています。よろしいですか？",
			"파트너가 하루 동안 자려고 합니다. 괜찮으십니까?",
			"您的夥伴想睡一天。可以嗎？")
		.Add("REFII_F2_CONSENT_SLEEP_WEEK", "Your partner wants to sleep for a week. Is that all right?",
			"Votre partenaire veut dormir une semaine. Êtes-vous d'accord ?",
			"Dein Partner möchte eine Woche lang schlafen. Ist das in Ordnung?",
			"Il tuo compagno vuole dormire una settimana. Va bene?",
			"Tu compañero quiere dormir una semana. ¿Te parece bien?",
			"Напарник хочет проспать неделю. Вы не против?",
			"Twój partner chce spać przez tydzień. Zgadzasz się?",
			"Tvůj partner chce spát celý týden. Souhlasíš?",
			"A társad egy hétig szeretne aludni. Rendben van?",
			"パートナーが 1 週間眠ろうとしています。よろしいですか？",
			"파트너가 일주일 동안 자려고 합니다. 괜찮으십니까?",
			"您的夥伴想睡一週。可以嗎？")
		.Add("REFII_F2_CONSENT_SLEEP", "Your partner wants to sleep a while. Is that all right?",
			"Votre partenaire veut dormir un moment. Êtes-vous d'accord ?",
			"Dein Partner möchte eine Weile schlafen. Ist das in Ordnung?",
			"Il tuo compagno vuole dormire un po'. Va bene?",
			"Tu compañero quiere dormir un rato. ¿Te parece bien?",
			"Напарник хочет немного поспать. Вы не против?",
			"Twój partner chce się trochę przespać. Zgadzasz się?",
			"Tvůj partner se chce chvíli vyspat. Souhlasíš?",
			"A társad szeretne aludni egy kicsit. Rendben van?",
			"パートナーがしばらく眠ろうとしています。よろしいですか？",
			"파트너가 잠시 자려고 합니다. 괜찮으십니까?",
			"您的夥伴想睡一會兒。可以嗎？")
		.Add("REFII_F2_CONSENT_BED", "Your partner wants to take someone to bed. Is that all right?",
			"Votre partenaire veut emmener quelqu'un au lit. Êtes-vous d'accord ?",
			"Dein Partner möchte jemanden mit ins Bett nehmen. Ist das in Ordnung?",
			"Il tuo compagno vuole portare qualcuno a letto. Va bene?",
			"Tu compañero quiere llevarse a alguien a la cama. ¿Te parece bien?",
			"Напарник хочет уединиться с кем-то в постели. Вы не против?",
			"Twój partner chce zabrać kogoś do łóżka. Zgadzasz się?",
			"Tvůj partner chce někoho vzít do postele. Souhlasíš?",
			"A társad ágyba vinne valakit. Rendben van?",
			"パートナーが誰かとベッドを共にしようとしています。よろしいですか？",
			"파트너가 누군가와 잠자리를 하려고 합니다. 괜찮으십니까?",
			"您的夥伴想帶某人上床。可以嗎？")
		.Add("REFII_F2_CONSENT_PROPOSAL", "Your partner asks you to marry them. Will you?",
			"Votre partenaire vous demande en mariage. Acceptez-vous ?",
			"Dein Partner macht dir einen Heiratsantrag. Willst du?",
			"Il tuo compagno ti chiede di sposarlo. Accetti?",
			"Tu compañero te pide matrimonio. ¿Aceptas?",
			"Напарник делает вам предложение. Вы согласны?",
			"Twój partner prosi cię o rękę. Zgadzasz się?",
			"Tvůj partner tě žádá o ruku. Vezmeš si ho?",
			"A társad megkéri a kezed. Igent mondasz?",
			"パートナーがあなたにプロポーズしています。受けますか？",
			"파트너가 청혼했습니다. 받아들이시겠습니까?",
			"您的夥伴向您求婚。您願意嗎？")
		.Add("REFII_F2_CONSENT_BUSINESS",
			"Your partner offers you a business partnership: you would share every property either of you buys from now on, and its rent. Do you accept?",
			"Votre partenaire vous propose un partenariat commercial : vous partageriez désormais chaque propriété que l'un de vous achètera, ainsi que son loyer. Acceptez-vous ?",
			"Dein Partner bietet dir eine Geschäftspartnerschaft an: Ab jetzt würdet ihr jedes Grundstück, das einer von euch kauft, und seine Miete teilen. Nimmst du an?",
			"Il tuo compagno ti propone una società d'affari: d'ora in poi condividereste ogni proprietà acquistata da uno di voi e il suo affitto. Accetti?",
			"Tu compañero te ofrece una sociedad comercial: a partir de ahora compartiríais cada propiedad que compre cualquiera de los dos, y su alquiler. ¿Aceptas?",
			"Напарник предлагает вам деловое партнёрство: с этого момента вы делили бы каждую постройку, купленную любым из вас, и арендную плату за неё. Принять?",
			"Twój partner proponuje ci spółkę handlową: od teraz dzielilibyście każdą nieruchomość kupioną przez któreś z was oraz czynsz z niej. Zgadzasz się?",
			"Tvůj partner ti nabízí obchodní partnerství: od teď byste sdíleli každou nemovitost, kterou kdokoli z vás koupí, i nájem z ní. Přijímáš?",
			"A társad üzleti társulást ajánl: mostantól minden ingatlanon és a bérleti díján osztoznátok, amelyet bármelyikőtök megvesz. Elfogadod?",
			"パートナーがビジネスパートナーシップを申し出ています。今後どちらかが購入した物件とその賃料はすべて共有になります。承認しますか？",
			"파트너가 사업 동업을 제안했습니다. 앞으로 두 사람 중 누가 구입한 부동산이든 그 임대료와 함께 공유합니다. 수락하시겠습니까?",
			"您的夥伴向您提議事業合夥：從現在起，你們任一方購買的每處房產及其租金都將共享。您接受嗎？")
		.Add("REFII_F2_CONSENT_ASK", "Your partner asks for your consent. Is that all right?",
			"Votre partenaire demande votre accord. Êtes-vous d'accord ?",
			"Dein Partner bittet um deine Zustimmung. Ist das in Ordnung?",
			"Il tuo compagno chiede il tuo consenso. Va bene?",
			"Tu compañero pide tu consentimiento. ¿Te parece bien?",
			"Напарник просит вашего согласия. Вы не против?",
			"Twój partner prosi o twoją zgodę. Zgadzasz się?",
			"Tvůj partner žádá o tvůj souhlas. Souhlasíš?",
			"A társad a beleegyezésedet kéri. Rendben van?",
			"パートナーがあなたの同意を求めています。よろしいですか？",
			"파트너가 동의를 구하고 있습니다. 괜찮으십니까?",
			"您的夥伴請求您的同意。可以嗎？")
		.Add("REFII_F2_CONSENT_MARRIED", "You are married.", "Vous êtes mariés.", "Ihr seid verheiratet.",
			"Siete sposati.", "Estáis casados.", "Вы вступили в брак.", "Jesteście małżeństwem.", "Jste manželé.",
			"Összeházasodtatok.", "結婚しました。", "결혼했습니다.", "你們已結婚。")
		.Add("REFII_F2_CONSENT_PARTNERS", "You are now business partners.", "Vous êtes désormais associés.",
			"Ihr seid jetzt Geschäftspartner.", "Ora siete soci in affari.", "Ahora sois socios comerciales.",
			"Теперь вы деловые партнёры.", "Jesteście teraz wspólnikami.", "Teď jste obchodní partneři.",
			"Mostantól üzlettársak vagytok.", "ビジネスパートナーになりました。", "이제 동업자가 되었습니다.",
			"你們現在是事業合夥人。")
		.Add("REFII_F2_CONSENT_NO_SLEEP", "Your partner doesn't want to sleep now.",
			"Votre partenaire ne veut pas dormir maintenant.", "Dein Partner möchte jetzt nicht schlafen.",
			"Il tuo compagno non vuole dormire adesso.", "Tu compañero no quiere dormir ahora.",
			"Напарник не хочет сейчас спать.", "Twój partner nie chce teraz spać.", "Tvůj partner teď nechce spát.",
			"A társad most nem akar aludni.", "パートナーは今は眠りたくないようです。", "파트너가 지금은 자고 싶어 하지 않습니다.",
			"您的夥伴現在不想睡覺。")
		.Add("REFII_F2_CONSENT_NO_BED", "Your partner would rather you didn't.", "Votre partenaire préférerait que non.",
			"Dein Partner wäre dir dankbar, wenn du es lässt.", "Il tuo compagno preferirebbe di no.",
			"Tu compañero preferiría que no.", "Напарник предпочёл бы, чтобы вы этого не делали.",
			"Twój partner wolałby, żebyś tego nie robił.", "Tvůj partner by byl radši, kdybys to nedělal.",
			"A társad jobban örülne, ha nem tennéd.", "パートナーはやめてほしいようです。",
			"파트너는 그러지 않기를 바랍니다.", "您的夥伴希望您不要這麼做。")
		.Add("REFII_F2_CONSENT_NO_PROPOSAL", "Your partner declined your proposal.",
			"Votre partenaire a refusé votre demande en mariage.", "Dein Partner hat deinen Antrag abgelehnt.",
			"Il tuo compagno ha rifiutato la tua proposta.", "Tu compañero ha rechazado tu propuesta.",
			"Напарник отклонил ваше предложение.", "Twój partner odrzucił twoje oświadczyny.",
			"Tvůj partner odmítl tvou nabídku k sňatku.", "A társad visszautasította a leánykérésedet.",
			"パートナーはプロポーズを断りました。", "파트너가 청혼을 거절했습니다.", "您的夥伴拒絕了您的求婚。")
		.Add("REFII_F2_CONSENT_NO_BUSINESS", "Your partner declined the partnership.",
			"Votre partenaire a refusé le partenariat.", "Dein Partner hat die Partnerschaft abgelehnt.",
			"Il tuo compagno ha rifiutato la società.", "Tu compañero ha rechazado la sociedad.",
			"Напарник отклонил партнёрство.", "Twój partner odrzucił spółkę.", "Tvůj partner odmítl partnerství.",
			"A társad visszautasította a társulást.", "パートナーはパートナーシップを断りました。",
			"파트너가 동업을 거절했습니다.", "您的夥伴拒絕了合夥。")
		.Add("REFII_F2_CONSENT_NO", "Your partner said no.", "Votre partenaire a dit non.", "Dein Partner hat Nein gesagt.",
			"Il tuo compagno ha detto di no.", "Tu compañero ha dicho que no.", "Напарник отказал.",
			"Twój partner odmówił.", "Tvůj partner řekl ne.", "A társad nemet mondott.", "パートナーは断りました。",
			"파트너가 거절했습니다.", "您的夥伴拒絕了。")
		// The World Map's own Properties category (Fable2UiTemplates, Engine_UiGameTemplates).
		.Add("REFII_F2_MAP_PROPERTIES", "Properties", "Propriétés", "Immobilien", "Proprietà", "Propiedades", "Недвижимость",
			"Nieruchomości", "Nemovitosti", "Ingatlanok", "不動産", "부동산", "房產")
		// Decorate mode: its panel, its notices and the furniture kinds (Engine_UiDecorate, GameDecorate, Engine_DecorateCatalog).
		.Add("REFII_F2_DECORATE_TITLE", "Decorate", "Décorer", "Einrichten", "Arreda", "Decorar", "Обстановка", "Urządzanie",
			"Zařizování", "Berendezés", "模様替え", "꾸미기", "裝潢")
		.Add("REFII_F2_DECORATE_INVENTORY", "Furniture inventory", "Inventaire du mobilier", "Möbelinventar",
			"Inventario mobili", "Inventario de muebles", "Мебель в инвентаре", "Meble w ekwipunku", "Nábytek v inventáři",
			"Bútorkészlet", "家具の所持品", "가구 소지품", "家具物品欄")
		.Add("REFII_F2_DECORATE_SELECT_PLACE", "Select / place", "Choisir / placer", "Wählen / platzieren",
			"Seleziona / posiziona", "Seleccionar / colocar", "Выбрать / поставить", "Wybierz / umieść", "Vybrat / umístit",
			"Kiválasztás / elhelyezés", "選択 / 配置", "선택 / 배치", "選擇 / 放置")
		.Add("REFII_F2_DECORATE_DESELECT", "Deselect", "Désélectionner", "Abwählen", "Deseleziona", "Deseleccionar",
			"Снять выбор", "Odznacz", "Zrušit výběr", "Kijelölés megszüntetése", "選択解除", "선택 해제", "取消選擇")
		.Add("REFII_F2_DECORATE_INVENTORY_SHORT", "Inventory", "Inventaire", "Inventar", "Inventario", "Inventario",
			"Инвентарь", "Ekwipunek", "Inventář", "Készlet", "所持品", "소지품", "物品欄")
		.Add("REFII_F2_DECORATE_EXIT_MODE", "Exit mode", "Quitter le mode", "Modus beenden", "Esci dalla modalità",
			"Salir del modo", "Выйти из режима", "Wyjdź z trybu", "Ukončit režim", "Kilépés a módból", "モード終了", "모드 끝내기", "結束模式")
		.Add("REFII_F2_DECORATE_COLLISION_ON", "Collision: On", "Collisions : activées", "Kollision: Ein",
			"Collisioni: attive", "Colisión: activada", "Столкновения: вкл.", "Kolizje: wł.", "Kolize: zapnuto", "Ütközés: be",
			"衝突判定: オン", "충돌: 켜기", "碰撞：開啟")
		.Add("REFII_F2_DECORATE_COLLISION_OFF", "Collision: Off", "Collisions : désactivées", "Kollision: Aus",
			"Collisioni: disattive", "Colisión: desactivada", "Столкновения: выкл.", "Kolizje: wył.", "Kolize: vypnuto",
			"Ütközés: ki", "衝突判定: オフ", "충돌: 끄기", "碰撞：關閉")
		.Add("REFII_F2_DECORATE_PUT_AWAY", "Put away", "Ranger", "Wegräumen", "Metti via", "Guardar", "Убрать", "Schowaj",
			"Uklidit", "Elrakás", "片付ける", "치우기", "收起")
		.Add("REFII_F2_DECORATE_PREVIEW", "Preview only — confirm to place", "Aperçu seulement — confirmez pour placer",
			"Nur Vorschau – zum Platzieren bestätigen", "Solo anteprima: conferma per posizionare",
			"Solo vista previa: confirma para colocar", "Только предпросмотр — подтвердите, чтобы поставить",
			"Tylko podgląd — potwierdź, aby umieścić", "Jen náhled — potvrď umístění",
			"Csak előnézet — erősítsd meg az elhelyezéshez", "プレビューのみ — 決定で配置", "미리 보기입니다 — 확인하면 배치됩니다", "僅為預覽 — 確認後放置")
		.Add("REFII_F2_DECORATE_AIM", "Aim at an object and press A", "Visez un objet et appuyez sur A",
			"Ziele auf ein Objekt und drücke A", "Mira a un oggetto e premi A", "Apunta a un objeto y pulsa A",
			"Наведитесь на предмет и нажмите A", "Wyceluj w przedmiot i naciśnij A", "Zamiř na předmět a stiskni A",
			"Célozz meg egy tárgyat, és nyomd meg az A gombot", "オブジェクトに狙いを合わせてAを押してください", "물체를 조준하고 A를 누르십시오", "請瞄準物件並按下 A")
		.Add("REFII_F2_DECORATE_CLICK", "Click an object to select it", "Cliquez sur un objet pour le choisir",
			"Klicke auf ein Objekt, um es auszuwählen", "Fai clic su un oggetto per selezionarlo",
			"Haz clic en un objeto para seleccionarlo", "Щёлкните по предмету, чтобы выбрать его",
			"Kliknij przedmiot, aby go wybrać", "Klikni na předmět a vyber ho", "Kattints egy tárgyra a kiválasztásához",
			"オブジェクトをクリックして選択", "물체를 클릭하여 선택하십시오", "請點選物件以選擇")
		.Add("REFII_F2_DECORATE_NO_OBJECTS", "No movable objects found", "Aucun objet déplaçable",
			"Keine beweglichen Objekte gefunden", "Nessun oggetto spostabile trovato", "No hay objetos que se puedan mover",
			"Нет предметов, которые можно передвинуть", "Brak przedmiotów do przeniesienia",
			"Nenalezeny žádné přemístitelné předměty", "Nincs mozgatható tárgy", "動かせるオブジェクトがありません", "옮길 수 있는 물체가 없습니다",
			"找不到可移動的物件")
		.Add("REFII_F2_DECORATE_NO_FURNITURE", "No furniture in your inventory",
			"Vous n'avez aucun meuble dans votre inventaire", "Keine Möbel im Inventar", "Nessun mobile nell'inventario",
			"No tienes muebles en el inventario", "В инвентаре нет мебели", "Brak mebli w ekwipunku",
			"V inventáři nemáš žádný nábytek", "Nincs bútor a készletedben", "所持品に家具がありません", "소지품에 가구가 없습니다", "您的物品欄中沒有家具")
		.Add("REFII_F2_DECORATE_DONE", "Done", "Terminé", "Fertig", "Fatto", "Hecho", "Готово", "Gotowe", "Hotovo", "Kész",
			"完了", "완료", "完成")
		.Add("REFII_F2_DECORATE_CONFIRM", "Confirm", "Confirmer", "Bestätigen", "Conferma", "Confirmar", "Подтвердить",
			"Potwierdź", "Potvrdit", "Megerősítés", "決定", "확인", "確認")
		.Add("REFII_F2_DECORATE_NOT_THIS_HOME", "Select an object belonging to this home",
			"Choisissez un objet de cette maison", "Wähle ein Objekt aus diesem Haus", "Seleziona un oggetto di questa casa",
			"Selecciona un objeto de esta casa", "Выберите предмет из этого дома", "Wybierz przedmiot z tego domu",
			"Vyber předmět z tohoto domu", "Válassz egy ehhez a házhoz tartozó tárgyat", "この家のオブジェクトを選択してください",
			"이 집에 속한 물체를 선택하십시오", "請選擇屬於這棟房屋的物件")
		.Add("REFII_F2_DECORATE_GONE", "That item is no longer available", "Cet objet n'est plus disponible",
			"Dieser Gegenstand ist nicht mehr verfügbar", "Questo oggetto non è più disponibile",
			"Ese objeto ya no está disponible", "Этот предмет больше недоступен", "Ten przedmiot nie jest już dostępny",
			"Tento předmět už není k dispozici", "Ez a tárgy már nem érhető el", "そのアイテムはもうありません", "그 물건은 더 이상 사용할 수 없습니다",
			"該物品已無法使用")
		.Add("REFII_F2_DECORATE_COULD_NOT_MOVE", "Could not move this object. Try again.",
			"Impossible de déplacer cet objet. Réessayez.", "Dieses Objekt konnte nicht bewegt werden. Versuche es erneut.",
			"Impossibile spostare questo oggetto. Riprova.", "No se pudo mover este objeto. Inténtalo de nuevo.",
			"Не удалось передвинуть предмет. Попробуйте ещё раз.", "Nie można przenieść tego przedmiotu. Spróbuj ponownie.",
			"Předmět nelze přesunout. Zkus to znovu.", "A tárgyat nem sikerült áthelyezni. Próbáld újra.",
			"このオブジェクトを動かせませんでした。もう一度お試しください。", "이 물체를 옮길 수 없습니다. 다시 시도하십시오.", "無法移動此物件，請再試一次。")
		.Add("REFII_F2_DECORATE_NOT_CONFIRMED", "The game did not confirm that action. Try again.",
			"Le jeu n'a pas confirmé cette action. Réessayez.", "Das Spiel hat die Aktion nicht bestätigt. Versuche es erneut.",
			"Il gioco non ha confermato l'azione. Riprova.", "El juego no confirmó esa acción. Inténtalo de nuevo.",
			"Игра не подтвердила действие. Попробуйте ещё раз.", "Gra nie potwierdziła tej czynności. Spróbuj ponownie.",
			"Hra akci nepotvrdila. Zkus to znovu.", "A játék nem erősítette meg a műveletet. Próbáld újra.",
			"ゲームがその操作を確認しませんでした。もう一度お試しください。", "게임이 그 동작을 확인하지 않았습니다. 다시 시도하십시오.", "遊戲未確認該動作，請再試一次。")
		.Add("REFII_F2_DECORATE_PREVIEW_FAILED", "This furniture preview could not be loaded",
			"Impossible de charger l'aperçu de ce meuble", "Die Vorschau dieses Möbelstücks konnte nicht geladen werden",
			"Impossibile caricare l'anteprima di questo mobile", "No se pudo cargar la vista previa de este mueble",
			"Не удалось загрузить предпросмотр мебели", "Nie można wczytać podglądu tego mebla",
			"Náhled tohoto nábytku nelze načíst", "A bútor előnézete nem tölthető be", "この家具のプレビューを読み込めませんでした",
			"이 가구의 미리 보기를 불러올 수 없습니다", "無法載入此家具的預覽")
		.Add("REFII_F2_DECORATE_STOPPED", "Movement stopped by collision", "Déplacement bloqué par une collision",
			"Bewegung durch Kollision gestoppt", "Movimento bloccato da una collisione", "Movimiento detenido por una colisión",
			"Движение остановлено столкновением", "Ruch zatrzymany przez kolizję", "Pohyb zastaven kolizí",
			"A mozgást ütközés állította meg", "衝突により移動が止まりました", "충돌로 이동이 멈췄습니다", "因碰撞而停止移動")
		.Add("REFII_F2_DECORATE_KEEP_INSIDE", "Keep the object inside this home",
			"Gardez l'objet à l'intérieur de cette maison", "Lass das Objekt in diesem Haus",
			"Tieni l'oggetto all'interno di questa casa", "Mantén el objeto dentro de esta casa",
			"Предмет должен оставаться в доме", "Zostaw przedmiot wewnątrz tego domu", "Nech předmět uvnitř tohoto domu",
			"A tárgy maradjon a házon belül", "オブジェクトはこの家の中に置いてください", "물체를 이 집 안에 두십시오", "請將物件留在這棟房屋內")
		.Add("REFII_F2_DECORATE_WAITING_INTERIOR", "Waiting for this home's interior",
			"Chargement de l'intérieur de la maison", "Warte auf das Innere dieses Hauses",
			"In attesa degli interni della casa", "Esperando el interior de esta casa", "Ожидание интерьера дома",
			"Oczekiwanie na wnętrze domu", "Čeká se na interiér domu", "Várakozás a ház belsejére", "家の内装を待っています",
			"집 내부를 기다리는 중입니다", "正在等待房屋內部")
		.Add("REFII_F2_DECORATE_BLOCKED", "Blocked by another object or surface", "Bloqué par un autre objet ou une surface",
			"Von einem anderen Objekt oder einer Fläche blockiert", "Bloccato da un altro oggetto o da una superficie",
			"Bloqueado por otro objeto o superficie", "Мешает другой предмет или поверхность",
			"Blokuje inny przedmiot lub powierzchnia", "Blokuje jiný předmět nebo povrch",
			"Egy másik tárgy vagy felület útban van", "他のオブジェクトか面に阻まれています", "다른 물체나 표면에 막혀 있습니다", "被其他物件或表面擋住")
		.Add("REFII_F2_DECORATE_WAIT_PREVIEW", "Wait for the furniture preview before placing",
			"Attendez l'aperçu du meuble avant de le placer", "Warte vor dem Platzieren auf die Möbelvorschau",
			"Attendi l'anteprima del mobile prima di posizionarlo", "Espera a la vista previa del mueble antes de colocarlo",
			"Дождитесь предпросмотра мебели, прежде чем ставить", "Zaczekaj na podgląd mebla przed umieszczeniem",
			"Před umístěním počkej na náhled nábytku", "Elhelyezés előtt várd meg a bútor előnézetét", "配置する前に家具のプレビューを待ってください",
			"배치하기 전에 가구 미리 보기를 기다리십시오", "放置前請等待家具預覽")
		.Add("REFII_F2_DECORATE_WAIT_OBJECT", "Wait for the object to load", "Attendez le chargement de l'objet",
			"Warte, bis das Objekt geladen ist", "Attendi il caricamento dell'oggetto", "Espera a que se cargue el objeto",
			"Дождитесь загрузки предмета", "Zaczekaj na wczytanie przedmiotu", "Počkej, až se předmět načte",
			"Várd meg, amíg a tárgy betöltődik", "オブジェクトの読み込みを待ってください", "물체를 불러올 때까지 기다리십시오", "請等待物件載入")
		.Add("REFII_F2_DECORATE_ENTER_DEGREES", "Enter degrees; Enter to accept, Esc to cancel",
			"Saisissez les degrés ; Entrée pour valider, Échap pour annuler",
			"Grad eingeben; Eingabe zum Übernehmen, Esc zum Abbrechen",
			"Inserisci i gradi; Invio per confermare, Esc per annullare",
			"Introduce los grados; Intro para aceptar, Esc para cancelar", "Введите градусы; Enter — принять, Esc — отмена",
			"Wpisz stopnie; Enter, aby zatwierdzić, Esc, aby anulować", "Zadej stupně; Enter potvrdí, Esc zruší",
			"Add meg a fokot; Enter: elfogadás, Esc: mégse", "角度を入力: Enterで決定、Escでキャンセル", "각도를 입력하십시오. Enter: 확인, Esc: 취소",
			"請輸入角度；按 Enter 確認，按 Esc 取消")
		.Add("REFII_F2_DECORATE_BAD_ANGLE", "Enter a valid angle", "Saisissez un angle valide",
			"Gib einen gültigen Winkel ein", "Inserisci un angolo valido", "Introduce un ángulo válido",
			"Введите допустимый угол", "Wpisz prawidłowy kąt", "Zadej platný úhel", "Adj meg érvényes szöget", "有効な角度を入力してください",
			"올바른 각도를 입력하십시오", "請輸入有效的角度")
		.Add("REFII_F2_DECORATE_KIND_OBJECT", "Object", "Objet", "Objekt", "Oggetto", "Objeto", "Предмет", "Przedmiot",
			"Předmět", "Tárgy", "オブジェクト", "물체", "物件")
		.Add("REFII_F2_DECORATE_KIND_SINGLE_BED", "Single bed", "Lit simple", "Einzelbett", "Letto singolo",
			"Cama individual", "Односпальная кровать", "Łóżko pojedyncze", "Jednolůžko", "Egyszemélyes ágy", "シングルベッド",
			"1인용 침대", "單人床")
		.Add("REFII_F2_DECORATE_KIND_DOUBLE_BED", "Double bed", "Lit double", "Doppelbett", "Letto matrimoniale",
			"Cama de matrimonio", "Двуспальная кровать", "Łóżko podwójne", "Dvoulůžko", "Franciaágy", "ダブルベッド", "2인용 침대", "雙人床")
		.Add("REFII_F2_DECORATE_KIND_WARDROBE", "Wardrobe", "Armoire", "Kleiderschrank", "Armadio", "Armario",
			"Платяной шкаф", "Szafa", "Šatní skříň", "Ruhásszekrény", "衣装だんす", "옷장", "衣櫃")
		.Add("REFII_F2_DECORATE_KIND_ARMCHAIR", "Armchair", "Fauteuil", "Sessel", "Poltrona", "Sillón", "Кресло", "Fotel",
			"Křeslo", "Fotel", "肘掛け椅子", "안락의자", "扶手椅")
		.Add("REFII_F2_DECORATE_KIND_CUPBOARD", "Cupboard", "Placard", "Schrank", "Credenza", "Alacena", "Шкаф", "Kredens",
			"Skříňka", "Szekrény", "戸棚", "찬장", "櫥櫃")
		.Add("REFII_F2_DECORATE_KIND_DRAWERS", "Drawers", "Chiffonnier", "Kommode", "Cassettiera", "Cajonera", "Комод",
			"Komoda", "Prádelník", "Fiókos szekrény", "引き出し", "서랍장", "抽屜櫃")
		.Add("REFII_F2_DECORATE_KIND_DRESSER", "Dresser", "Coiffeuse", "Frisierkommode", "Toeletta", "Tocador",
			"Туалетный столик", "Toaletka", "Toaletní stolek", "Fésülködőasztal", "ドレッサー", "화장대", "梳妝台")
		.Add("REFII_F2_DECORATE_KIND_SINK", "Sink", "Évier", "Spüle", "Lavello", "Fregadero", "Раковина", "Zlew", "Dřez",
			"Mosogató", "流し台", "개수대", "水槽")
		.Add("REFII_F2_DECORATE_KIND_STOVE", "Stove", "Fourneau", "Herd", "Stufa", "Fogón", "Печь", "Piec", "Kamna",
			"Tűzhely", "かまど", "화덕", "爐灶")
		.Add("REFII_F2_DECORATE_KIND_DINING_TABLE", "Dining table", "Table à manger", "Esstisch", "Tavolo da pranzo",
			"Mesa de comedor", "Обеденный стол", "Stół jadalny", "Jídelní stůl", "Étkezőasztal", "ダイニングテーブル", "식탁", "餐桌")
		.Add("REFII_F2_DECORATE_KIND_BEDSIDE_TABLE", "Bedside table", "Table de chevet", "Nachttisch", "Comodino",
			"Mesilla de noche", "Прикроватная тумбочка", "Szafka nocna", "Noční stolek", "Éjjeliszekrény", "ナイトテーブル", "협탁",
			"床頭櫃")
		.Add("REFII_F2_DECORATE_KIND_TABLE", "Table", "Table", "Tisch", "Tavolo", "Mesa", "Стол", "Stół", "Stůl", "Asztal",
			"テーブル", "탁자", "桌子")
		.Add("REFII_F2_DECORATE_KIND_DECORATION", "Decoration", "Décoration", "Dekoration", "Decorazione", "Decoración",
			"Украшение", "Dekoracja", "Dekorace", "Dekoráció", "装飾品", "장식품", "裝飾品")
		.Add("REFII_F2_DECORATE_HELP_KEYS",
			"Click / Enter   Select or confirm\nMouse   Move preview\nWASD   Camera   /   RMB   Look\nQ / E   Camera down / up\nWheel   Item up / down; otherwise zoom\nComma / period   Rotate 45 degrees\nZ / C   Rotate   /   F / R   Item height\nClick X / Y / Z   Edit rotation\nEnter   Accept angle   /   Esc   Cancel\nShift   Faster   /   Ctrl   Slower\nDelete   Put away\nTab   Furniture inventory\nK   Collision on / off\nU   Hide UI   /   H   Controls\nF10   Exit Decorate mode",
			"Clic / Entrée   Choisir ou confirmer\nSouris   Déplacer l'aperçu\nWASD   Caméra   /   Clic droit   Regarder\nQ / E   Caméra bas / haut\nMolette   Objet bas / haut ; sinon zoom\nVirgule / point   Pivoter de 45 degrés\nZ / C   Pivoter   /   F / R   Hauteur de l'objet\nClic sur X / Y / Z   Modifier la rotation\nEntrée   Valider l'angle   /   Échap   Annuler\nMaj   Plus vite   /   Ctrl   Plus lent\nSuppr   Ranger\nTab   Inventaire du mobilier\nK   Collisions oui / non\nU   Masquer l'interface   /   H   Commandes\nF10   Quitter le mode Décorer",
			"Klick / Eingabe   Auswählen oder bestätigen\nMaus   Vorschau bewegen\nWASD   Kamera   /   RMT   Umsehen\nQ / E   Kamera runter / hoch\nMausrad   Objekt runter / hoch; sonst Zoom\nKomma / Punkt   45 Grad drehen\nZ / C   Drehen   /   F / R   Objekthöhe\nKlick auf X / Y / Z   Drehung bearbeiten\nEingabe   Winkel übernehmen   /   Esc   Abbrechen\nUmschalt   Schneller   /   Strg   Langsamer\nEntf   Wegräumen\nTab   Möbelinventar\nK   Kollision ein / aus\nU   UI ausblenden   /   H   Steuerung\nF10   Einrichten beenden",
			"Clic / Invio   Seleziona o conferma\nMouse   Sposta anteprima\nWASD   Telecamera   /   Tasto destro   Guarda\nQ / E   Telecamera giù / su\nRotellina   Oggetto giù / su; altrimenti zoom\nVirgola / punto   Ruota di 45 gradi\nZ / C   Ruota   /   F / R   Altezza oggetto\nClic su X / Y / Z   Modifica rotazione\nInvio   Conferma angolo   /   Esc   Annulla\nMaiusc   Più veloce   /   Ctrl   Più lento\nCanc   Metti via\nTab   Inventario mobili\nK   Collisioni sì / no\nU   Nascondi interfaccia   /   H   Comandi\nF10   Esci da Arreda",
			"Clic / Intro   Seleccionar o confirmar\nRatón   Mover vista previa\nWASD   Cámara   /   Botón derecho   Mirar\nQ / E   Cámara abajo / arriba\nRueda   Objeto abajo / arriba; si no, zoom\nComa / punto   Girar 45 grados\nZ / C   Girar   /   F / R   Altura del objeto\nClic en X / Y / Z   Editar rotación\nIntro   Aceptar ángulo   /   Esc   Cancelar\nMayús   Más rápido   /   Ctrl   Más lento\nSupr   Guardar\nTab   Inventario de muebles\nK   Colisión sí / no\nU   Ocultar interfaz   /   H   Controles\nF10   Salir de Decorar",
			"Щелчок / Enter   Выбрать или подтвердить\nМышь   Двигать предпросмотр\nWASD   Камера   /   ПКМ   Обзор\nQ / E   Камера ниже / выше\nКолесо   Предмет ниже / выше; иначе масштаб\nЗапятая / точка   Повернуть на 45 градусов\nZ / C   Повернуть   /   F / R   Высота предмета\nЩелчок по X / Y / Z   Изменить поворот\nEnter   Принять угол   /   Esc   Отмена\nShift   Быстрее   /   Ctrl   Медленнее\nDelete   Убрать\nTab   Мебель в инвентаре\nK   Столкновения вкл. / выкл.\nU   Скрыть интерфейс   /   H   Управление\nF10   Выйти из режима обстановки",
			"Kliknięcie / Enter   Wybierz lub potwierdź\nMysz   Przesuń podgląd\nWASD   Kamera   /   PPM   Rozglądanie\nQ / E   Kamera w dół / w górę\nKółko   Przedmiot w dół / w górę; poza tym przybliżenie\nPrzecinek / kropka   Obróć o 45 stopni\nZ / C   Obróć   /   F / R   Wysokość przedmiotu\nKliknij X / Y / Z   Edytuj obrót\nEnter   Zatwierdź kąt   /   Esc   Anuluj\nShift   Szybciej   /   Ctrl   Wolniej\nDelete   Schowaj\nTab   Meble w ekwipunku\nK   Kolizje wł. / wył.\nU   Ukryj interfejs   /   H   Sterowanie\nF10   Wyjdź z urządzania",
			"Klik / Enter   Vybrat nebo potvrdit\nMyš   Posunout náhled\nWASD   Kamera   /   Pravé tlačítko   Rozhlížení\nQ / E   Kamera dolů / nahoru\nKolečko   Předmět dolů / nahoru; jinak přiblížení\nČárka / tečka   Otočit o 45 stupňů\nZ / C   Otočit   /   F / R   Výška předmětu\nKlik na X / Y / Z   Upravit otočení\nEnter   Potvrdit úhel   /   Esc   Zrušit\nShift   Rychleji   /   Ctrl   Pomaleji\nDelete   Uklidit\nTab   Nábytek v inventáři\nK   Kolize zap. / vyp.\nU   Skrýt rozhraní   /   H   Ovládání\nF10   Ukončit zařizování",
			"Kattintás / Enter   Kiválasztás vagy megerősítés\nEgér   Előnézet mozgatása\nWASD   Kamera   /   Jobb gomb   Nézelődés\nQ / E   Kamera le / fel\nGörgő   Tárgy le / fel; egyébként nagyítás\nVessző / pont   Forgatás 45 fokkal\nZ / C   Forgatás   /   F / R   Tárgy magassága\nKattintás: X / Y / Z   Forgatás szerkesztése\nEnter   Szög elfogadása   /   Esc   Mégse\nShift   Gyorsabban   /   Ctrl   Lassabban\nDelete   Elrakás\nTab   Bútorkészlet\nK   Ütközés be / ki\nU   Felület elrejtése   /   H   Irányítás\nF10   Kilépés a berendezésből",
			"クリック / Enter   選択・決定\nマウス   プレビューを移動\nWASD   カメラ   /   右クリック   視点\nQ / E   カメラ下降 / 上昇\nホイール   アイテム下 / 上 (それ以外はズーム)\nカンマ / ピリオド   45度回転\nZ / C   回転   /   F / R   アイテムの高さ\nX / Y / Z をクリック   回転を編集\nEnter   角度を決定   /   Esc   キャンセル\nShift   速く   /   Ctrl   遅く\nDelete   片付ける\nTab   家具の所持品\nK   衝突判定 オン / オフ\nU   UIを隠す   /   H   操作方法\nF10   模様替えを終了",
			"클릭 / Enter   선택 또는 확인\n마우스   미리 보기 이동\nWASD   카메라   /   오른쪽 버튼   시점\nQ / E   카메라 아래 / 위\n휠   물건 아래 / 위, 그 외에는 확대/축소\n쉼표 / 마침표   45도 회전\nZ / C   회전   /   F / R   물건 높이\nX / Y / Z 클릭   회전 편집\nEnter   각도 확인   /   Esc   취소\nShift   빠르게   /   Ctrl   느리게\nDelete   치우기\nTab   가구 소지품\nK   충돌 켜기 / 끄기\nU   UI 숨기기   /   H   조작법\nF10   꾸미기 끝내기",
			"點擊 / Enter   選擇或確認\n滑鼠   移動預覽\nWASD   鏡頭   /   右鍵   視角\nQ / E   鏡頭下降 / 上升\n滾輪   物品下移 / 上移；否則縮放\n逗號 / 句號   旋轉 45 度\nZ / C   旋轉   /   F / R   物品高度\n點擊 X / Y / Z   編輯旋轉\nEnter   確認角度   /   Esc   取消\nShift   加速   /   Ctrl   減速\nDelete   收起\nTab   家具物品欄\nK   碰撞開啟 / 關閉\nU   隱藏介面   /   H   操作方式\nF10   結束裝潢模式")
		.Add("REFII_F2_DECORATE_HELP_PAD",
			"Left stick   Move camera\nRight stick   Look around\nLT / RT   Camera down / up\nA   Select / confirm   /   B   Cancel\nLB / RB   Rotate preview\nD-pad up / down   Push / pull item\nD-pad left   Collision on / off\nY   Put away   /   Hold L3   Faster\nX   Furniture inventory\nView   Controls   /   R3   Hide UI\nMenu   Exit Decorate mode",
			"Stick gauche   Déplacer la caméra\nStick droit   Regarder autour\nLT / RT   Caméra bas / haut\nA   Choisir / confirmer   /   B   Annuler\nLB / RB   Pivoter l'aperçu\nCroix haut / bas   Pousser / tirer l'objet\nCroix gauche   Collisions oui / non\nY   Ranger   /   Maintenir L3   Plus vite\nX   Inventaire du mobilier\nAffichage   Commandes   /   R3   Masquer l'interface\nMenu   Quitter le mode Décorer",
			"Linker Stick   Kamera bewegen\nRechter Stick   Umsehen\nLT / RT   Kamera runter / hoch\nA   Auswählen / bestätigen   /   B   Abbrechen\nLB / RB   Vorschau drehen\nSteuerkreuz hoch / runter   Objekt schieben / ziehen\nSteuerkreuz links   Kollision ein / aus\nY   Wegräumen   /   L3 halten   Schneller\nX   Möbelinventar\nAnsicht   Steuerung   /   R3   UI ausblenden\nMenü   Einrichten beenden",
			"Levetta sinistra   Muovi telecamera\nLevetta destra   Guardati intorno\nLT / RT   Telecamera giù / su\nA   Seleziona / conferma   /   B   Annulla\nLB / RB   Ruota anteprima\nCroce direzionale su / giù   Spingi / tira oggetto\nCroce direzionale sinistra   Collisioni sì / no\nY   Metti via   /   Tieni premuto L3   Più veloce\nX   Inventario mobili\nVisualizza   Comandi   /   R3   Nascondi interfaccia\nMenu   Esci da Arreda",
			"Stick izquierdo   Mover cámara\nStick derecho   Mirar alrededor\nLT / RT   Cámara abajo / arriba\nA   Seleccionar / confirmar   /   B   Cancelar\nLB / RB   Girar vista previa\nCruceta arriba / abajo   Empujar / tirar del objeto\nCruceta izquierda   Colisión sí / no\nY   Guardar   /   Mantener L3   Más rápido\nX   Inventario de muebles\nVista   Controles   /   R3   Ocultar interfaz\nMenú   Salir de Decorar",
			"Левый стик   Двигать камеру\nПравый стик   Осмотреться\nLT / RT   Камера ниже / выше\nA   Выбрать / подтвердить   /   B   Отмена\nLB / RB   Повернуть предпросмотр\nКрестовина вверх / вниз   Отодвинуть / придвинуть предмет\nКрестовина влево   Столкновения вкл. / выкл.\nY   Убрать   /   Удерживать L3   Быстрее\nX   Мебель в инвентаре\nПросмотр   Управление   /   R3   Скрыть интерфейс\nМеню   Выйти из режима обстановки",
			"Lewa gałka   Ruch kamery\nPrawa gałka   Rozglądanie\nLT / RT   Kamera w dół / w górę\nA   Wybierz / potwierdź   /   B   Anuluj\nLB / RB   Obróć podgląd\nKrzyżak w górę / w dół   Odsuń / przysuń przedmiot\nKrzyżak w lewo   Kolizje wł. / wył.\nY   Schowaj   /   Przytrzymaj L3   Szybciej\nX   Meble w ekwipunku\nWidok   Sterowanie   /   R3   Ukryj interfejs\nMenu   Wyjdź z urządzania",
			"Levá páčka   Pohyb kamery\nPravá páčka   Rozhlížení\nLT / RT   Kamera dolů / nahoru\nA   Vybrat / potvrdit   /   B   Zrušit\nLB / RB   Otočit náhled\nKřížový ovladač nahoru / dolů   Odsunout / přisunout předmět\nKřížový ovladač doleva   Kolize zap. / vyp.\nY   Uklidit   /   Drž L3   Rychleji\nX   Nábytek v inventáři\nZobrazit   Ovládání   /   R3   Skrýt rozhraní\nNabídka   Ukončit zařizování",
			"Bal kar   Kamera mozgatása\nJobb kar   Körülnézés\nLT / RT   Kamera le / fel\nA   Kiválasztás / megerősítés   /   B   Mégse\nLB / RB   Előnézet forgatása\nIránygomb fel / le   Tárgy eltolása / közelítése\nIránygomb balra   Ütközés be / ki\nY   Elrakás   /   L3 nyomva tartása   Gyorsabban\nX   Bútorkészlet\nNézet   Irányítás   /   R3   Felület elrejtése\nMenü   Kilépés a berendezésből",
			"左スティック   カメラ移動\n右スティック   見回す\nLT / RT   カメラ下降 / 上昇\nA   選択 / 決定   /   B   キャンセル\nLB / RB   プレビューを回転\n方向パッド上 / 下   アイテムを押す / 引く\n方向パッド左   衝突判定 オン / オフ\nY   片付ける   /   L3長押し   速く\nX   家具の所持品\nビュー   操作方法   /   R3   UIを隠す\nメニュー   模様替えを終了",
			"왼쪽 스틱   카메라 이동\n오른쪽 스틱   둘러보기\nLT / RT   카메라 아래 / 위\nA   선택 / 확인   /   B   취소\nLB / RB   미리 보기 회전\n방향 패드 위 / 아래   물건 밀기 / 당기기\n방향 패드 왼쪽   충돌 켜기 / 끄기\nY   치우기   /   L3 길게 누르기   빠르게\nX   가구 소지품\n보기   조작법   /   R3   UI 숨기기\n메뉴   꾸미기 끝내기",
			"左搖桿   移動鏡頭\n右搖桿   環顧四周\nLT / RT   鏡頭下降 / 上升\nA   選擇 / 確認   /   B   取消\nLB / RB   旋轉預覽\n方向鍵上 / 下   推遠 / 拉近物品\n方向鍵左   碰撞開啟 / 關閉\nY   收起   /   按住 L3   加速\nX   家具物品欄\n檢視   操作方式   /   R3   隱藏介面\n選單   結束裝潢模式")
		// The Golden Cock's flow: skip childhood or New Game+ (Engine_NewGameDialog, GameGoldenCock).
		.Add("REFII_F2_GOLDEN_COCK_TITLE", "The Golden Cock", "Le Coq d'or", "Der Goldene Hahn", "Il Gallo d'oro",
			"El Gallo de Oro", "Золотой петух", "Złoty Kogut", "Zlatý kohout", "Az Aranykakas", "黄金の雄鶏", "황금 수탉", "金雞")
		.Add("REFII_F2_GOLDEN_COCK_CHECKING", "The Golden Cock: checking existing saves...",
			"Le Coq d'or : vérification des sauvegardes existantes...", "Der Goldene Hahn: Vorhandene Spielstände werden geprüft...",
			"Il Gallo d'oro: controllo dei salvataggi esistenti...", "El Gallo de Oro: comprobando las partidas guardadas...",
			"Золотой петух: проверка сохранений...", "Złoty Kogut: sprawdzanie istniejących zapisów...",
			"Zlatý kohout: kontrola uložených pozic...", "Az Aranykakas: a meglévő mentések ellenőrzése...",
			"黄金の雄鶏: セーブデータを確認しています...", "황금 수탉: 저장 파일을 확인하는 중입니다...", "金雞：正在檢查現有存檔...")
		.Add("REFII_F2_GOLDEN_COCK_UNREADABLE", "The Golden Cock: some saves could not be read",
			"Le Coq d'or : certaines sauvegardes n'ont pas pu être lues",
			"Der Goldene Hahn: Einige Spielstände konnten nicht gelesen werden",
			"Il Gallo d'oro: impossibile leggere alcuni salvataggi", "El Gallo de Oro: no se han podido leer algunas partidas",
			"Золотой петух: некоторые сохранения не удалось прочитать", "Złoty Kogut: nie udało się odczytać niektórych zapisów",
			"Zlatý kohout: některé uložené pozice se nepodařilo načíst", "Az Aranykakas: néhány mentést nem sikerült beolvasni",
			"黄金の雄鶏: 一部のセーブデータを読み込めませんでした", "황금 수탉: 일부 저장 파일을 읽을 수 없습니다",
			"金雞：部分存檔無法讀取")
		.Add("REFII_F2_GOLDEN_COCK_LEAVE", "Leave", "Partir", "Verlassen", "Esci", "Salir", "Уйти", "Odejdź", "Odejít",
			"Távozás", "立ち去る", "떠나기", "離開")
		.Add("REFII_F2_GOLDEN_COCK_STARTING", "Starting adulthood...", "Début de l'âge adulte...",
			"Das Erwachsenenleben beginnt...", "Inizio dell'età adulta...", "Comenzando la edad adulta...",
			"Начало взрослой жизни...", "Rozpoczynanie dorosłości...", "Začíná dospělost...", "A felnőttkor kezdete...",
			"大人時代を開始しています...", "성인기를 시작하는 중입니다...", "正在開始成年時期...")
		.Add("REFII_F2_GOLDEN_COCK_PLEASE_WAIT", "Please wait", "Veuillez patienter", "Bitte warten", "Attendere",
			"Espera, por favor", "Подождите", "Proszę czekać", "Čekej prosím", "Kérlek, várj", "お待ちください",
			"잠시 기다리십시오", "請稍候")
		.Add("REFII_F2_GOLDEN_COCK_CLOSE", "Close", "Fermer", "Schließen", "Chiudi", "Cerrar", "Закрыть", "Zamknij",
			"Zavřít", "Bezárás", "閉じる", "닫기", "關閉")
		.Add("REFII_F2_GOLDEN_COCK_SKIP", "Skip childhood", "Passer l'enfance", "Kindheit überspringen", "Salta l'infanzia",
			"Saltar la infancia", "Пропустить детство", "Pomiń dzieciństwo", "Přeskočit dětství", "Gyermekkor kihagyása",
			"子供時代をスキップ", "어린 시절 건너뛰기", "略過童年")
		.Add("REFII_F2_GOLDEN_COCK_SKIP_NEEDS_ADULT", "Skip childhood (requires an adult save)",
			"Passer l'enfance (nécessite une sauvegarde adulte)", "Kindheit überspringen (erfordert einen Erwachsenen-Spielstand)",
			"Salta l'infanzia (richiede un salvataggio da adulto)", "Saltar la infancia (requiere una partida adulta)",
			"Пропустить детство (нужно сохранение взрослого героя)", "Pomiń dzieciństwo (wymaga zapisu dorosłego bohatera)",
			"Přeskočit dětství (vyžaduje uloženou pozici dospělého hrdiny)", "Gyermekkor kihagyása (felnőtt mentés szükséges)",
			"子供時代をスキップ (大人のセーブデータが必要)", "어린 시절 건너뛰기 (성인 저장 파일 필요)", "略過童年（需要成年存檔）")
		.Add("REFII_F2_GOLDEN_COCK_NEW_GAME_PLUS", "New Game+", "Nouvelle partie+", "Neues Spiel+", "Nuova partita+",
			"Nueva partida+", "Новая игра+", "Nowa gra+", "Nová hra+", "Új játék+", "強くてニューゲーム", "새 게임+", "新遊戲+")
		.Add("REFII_F2_GOLDEN_COCK_CHOOSE_HERO", "Choose a completed hero ({0}/{1})",
			"Choisissez un héros ayant terminé le jeu ({0}/{1})", "Wähle einen Helden, der das Spiel beendet hat ({0}/{1})",
			"Scegli un eroe che ha completato il gioco ({0}/{1})", "Elige un héroe que haya terminado el juego ({0}/{1})",
			"Выберите героя, прошедшего игру ({0}/{1})", "Wybierz bohatera, który ukończył grę ({0}/{1})",
			"Vyber hrdinu, který dohrál hru ({0}/{1})", "Válassz egy hőst, aki végigjátszotta a játékot ({0}/{1})",
			"クリア済みのヒーローを選択 ({0}/{1})", "게임을 완료한 영웅을 선택하십시오 ({0}/{1})", "選擇已完成遊戲的英雄（{0}/{1}）")
		.Add("REFII_F2_GOLDEN_COCK_POSTERS_ASK", "Who did you give the wanted posters to?",
			"À qui avez-vous donné les avis de recherche ?", "Wem hast du die Steckbriefe gegeben?",
			"A chi hai dato i manifesti dei ricercati?", "¿A quién le diste los carteles de búsqueda?",
			"Кому вы отдали плакаты о розыске?", "Komu oddałeś listy gończe?", "Komu jsi dal plakáty o pátrání?",
			"Kinek adtad a körözési plakátokat?", "手配書を誰に渡しましたか?", "현상수배 전단을 누구에게 주었습니까?",
			"您把通緝海報交給了誰？")
		.Add("REFII_F2_GOLDEN_COCK_POSTERS_DEREK", "Derek - prosperous Old Town", "Derek - une Vieille Ville prospère",
			"Derek - eine wohlhabende Altstadt", "Derek - una Città Vecchia prospera", "Derek - una Ciudad Vieja próspera",
			"Дерек - процветающий Старый город", "Derek - zamożne Stare Miasto", "Derek - prosperující Staré Město",
			"Derek - virágzó Óváros", "デレク - 繁栄したオールドタウン", "데릭 - 번영한 올드 타운", "德瑞克 - 繁榮的舊城區")
		.Add("REFII_F2_GOLDEN_COCK_POSTERS_ARFUR", "Arfur - the slums", "Arfur - les taudis", "Arfur - die Elendsviertel",
			"Arfur - i bassifondi", "Arfur - los barrios bajos", "Арфур - трущобы", "Arfur - slumsy", "Arfur - slumy",
			"Arfur - a nyomornegyed", "アーファー - スラム街", "아퍼 - 빈민가", "亞弗 - 貧民窟")
		.Add("REFII_F2_GOLDEN_COCK_CONFIRM_PLUS", "Replace this hero's progress? Source save stays intact.",
			"Remplacer la progression de ce héros ? La sauvegarde d'origine reste intacte.",
			"Den Fortschritt dieses Helden ersetzen? Der Quell-Spielstand bleibt unverändert.",
			"Sostituire i progressi di questo eroe? Il salvataggio di origine resta intatto.",
			"¿Sustituir el progreso de este héroe? La partida de origen no se modifica.",
			"Заменить прогресс этого героя? Исходное сохранение не изменится.",
			"Zastąpić postępy tego bohatera? Zapis źródłowy pozostanie nienaruszony.",
			"Nahradit postup tohoto hrdiny? Zdrojová uložená pozice zůstane beze změny.",
			"Lecseréled ennek a hősnek a haladását? A forrásmentés érintetlen marad.",
			"このヒーローの進行状況を置き換えますか? 元のセーブデータはそのまま残ります。",
			"이 영웅의 진행 상황을 교체하시겠습니까? 원본 저장 파일은 그대로 유지됩니다.",
			"要取代此英雄的進度嗎？來源存檔將保持不變。")
		.Add("REFII_F2_GOLDEN_COCK_CONFIRM_SKIP", "Skip this hero's childhood?", "Passer l'enfance de ce héros ?",
			"Die Kindheit dieses Helden überspringen?", "Saltare l'infanzia di questo eroe?", "¿Saltar la infancia de este héroe?",
			"Пропустить детство этого героя?", "Pominąć dzieciństwo tego bohatera?", "Přeskočit dětství tohoto hrdiny?",
			"Kihagyod ennek a hősnek a gyermekkorát?", "このヒーローの子供時代をスキップしますか?",
			"이 영웅의 어린 시절을 건너뛰시겠습니까?", "要略過此英雄的童年嗎？")
		.Add("REFII_F2_GOLDEN_COCK_GO_BACK", "Go back", "Revenir", "Zurückgehen", "Torna indietro", "Volver",
			"Вернуться", "Wróć", "Vrátit se", "Visszalépés", "戻る", "돌아가기", "返回")
		.Add("REFII_F2_GOLDEN_COCK_BEGIN", "Begin adulthood - posters to {0}", "Commencer l'âge adulte - avis remis à {0}",
			"Erwachsenenleben beginnen - Steckbriefe an {0}", "Inizia l'età adulta - manifesti a {0}",
			"Comenzar la edad adulta - carteles para {0}", "Начать взрослую жизнь - плакаты отданы: {0}",
			"Rozpocznij dorosłość - listy gończe dla: {0}", "Začít dospělost - plakáty dostal: {0}",
			"Felnőttkor kezdése - a plakátokat kapta: {0}", "大人時代を始める - 手配書の相手: {0}",
			"성인기 시작 - 전단을 준 상대: {0}", "開始成年時期 - 海報交給：{0}")
		.Add("REFII_F2_GOLDEN_COCK_REFUSED",
			"The childhood transition was refused or failed. Reload this hero before trying again; see the game log for details.",
			"Le passage à l'âge adulte a été refusé ou a échoué. Rechargez ce héros avant de réessayer ; consultez le journal du jeu pour plus de détails.",
			"Der Übergang aus der Kindheit wurde abgelehnt oder ist fehlgeschlagen. Lade diesen Helden neu, bevor du es erneut versuchst; Details stehen im Spielprotokoll.",
			"Il passaggio dall'infanzia è stato rifiutato o non è riuscito. Ricarica questo eroe prima di riprovare; consulta il registro del gioco per i dettagli.",
			"El paso de la infancia se ha rechazado o ha fallado. Vuelve a cargar este héroe antes de intentarlo de nuevo; consulta el registro del juego para más detalles.",
			"Переход из детства отклонён или не удался. Перезагрузите этого героя, прежде чем пробовать снова; подробности — в журнале игры.",
			"Przejście z dzieciństwa zostało odrzucone lub się nie powiodło. Wczytaj ponownie tego bohatera, zanim spróbujesz jeszcze raz; szczegóły znajdziesz w dzienniku gry.",
			"Přechod z dětství byl odmítnut nebo selhal. Než to zkusíš znovu, načti tohoto hrdinu znovu; podrobnosti najdeš v protokolu hry.",
			"A gyermekkorból való átlépést elutasították, vagy nem sikerült. Mielőtt újra próbálkozol, töltsd be újra ezt a hőst; a részleteket a játék naplója tartalmazza.",
			"子供時代からの移行が拒否されたか、失敗しました。再試行する前にこのヒーローを読み込み直してください。詳細はゲームのログを確認してください。",
			"어린 시절 전환이 거부되었거나 실패했습니다. 다시 시도하기 전에 이 영웅을 다시 불러오십시오. 자세한 내용은 게임 로그를 확인하십시오.",
			"童年轉換遭到拒絕或失敗。請先重新載入此英雄再試一次；詳細資訊請參閱遊戲記錄。")
		.Add("REFII_F2_GOLDEN_COCK_UNCONFIRMED",
			"The game did not confirm the transition. Check the game state before continuing; reload this hero before retrying.",
			"Le jeu n'a pas confirmé le passage. Vérifiez l'état de la partie avant de continuer ; rechargez ce héros avant de réessayer.",
			"Das Spiel hat den Übergang nicht bestätigt. Prüfe den Spielstand, bevor du fortfährst; lade diesen Helden neu, bevor du es erneut versuchst.",
			"Il gioco non ha confermato il passaggio. Controlla lo stato della partita prima di continuare; ricarica questo eroe prima di riprovare.",
			"El juego no ha confirmado el paso. Comprueba el estado de la partida antes de continuar; vuelve a cargar este héroe antes de reintentarlo.",
			"Игра не подтвердила переход. Проверьте состояние игры, прежде чем продолжать; перезагрузите этого героя перед повторной попыткой.",
			"Gra nie potwierdziła przejścia. Sprawdź stan gry, zanim przejdziesz dalej; wczytaj ponownie tego bohatera przed kolejną próbą.",
			"Hra přechod nepotvrdila. Než budeš pokračovat, zkontroluj stav hry; před dalším pokusem načti tohoto hrdinu znovu.",
			"A játék nem erősítette meg az átlépést. Mielőtt folytatod, ellenőrizd a játék állapotát; újrapróbálás előtt töltsd be újra ezt a hőst.",
			"ゲームが移行を確認しませんでした。続ける前にゲームの状態を確認し、再試行する前にこのヒーローを読み込み直してください。",
			"게임이 전환을 확인하지 않았습니다. 계속하기 전에 게임 상태를 확인하고, 다시 시도하기 전에 이 영웅을 다시 불러오십시오.",
			"遊戲沒有確認轉換。繼續之前請檢查遊戲狀態；重試前請重新載入此英雄。")
		.Add("REFII_F2_GOLDEN_COCK_NOT_QUEUED", "The game could not queue the transition.",
			"Le jeu n'a pas pu programmer le passage.", "Das Spiel konnte den Übergang nicht einreihen.",
			"Il gioco non è riuscito a programmare il passaggio.", "El juego no ha podido programar el paso.",
			"Игре не удалось запланировать переход.", "Gra nie mogła zaplanować przejścia.", "Hra nemohla přechod naplánovat.",
			"A játék nem tudta előkészíteni az átlépést.", "ゲームは移行を予約できませんでした。",
			"게임에서 전환을 예약할 수 없습니다.", "遊戲無法排定轉換。")
		// Murgo's Mirror: its page, its rows' status lines and the side quest's text (Engine_UiMorphMirror,
		// Engine_MorphMirrorSettings, GameMorphMirror, Engine_MorphMirrorQuest writes these into each language's book).
		.Add("REFII_F2_MIRROR_NAME", "Murgo's Mirror", "Le Miroir de Murgo", "Murgos Spiegel", "Lo specchio di Murgo",
			"El espejo de Murgo", "Зеркало Мурго", "Lustro Murgo", "Murgovo zrcadlo", "Murgo tükre", "マーゴの鏡", "머고의 거울",
			"摩戈之鏡")
		.Add("REFII_F2_MIRROR_SUBTITLE", "Shape your appearance", "Façonnez votre apparence", "Gestalte dein Aussehen",
			"Modella il tuo aspetto", "Moldea tu aspecto", "Измените свою внешность", "Kształtuj swój wygląd",
			"Uprav si vzhled", "Formáld a külsődet", "外見を整える", "외모를 다듬으십시오", "塑造您的外貌")
		.Add("REFII_F2_MIRROR_APPLY", "Apply", "Appliquer", "Übernehmen", "Applica", "Aplicar", "Применить", "Zastosuj",
			"Použít", "Alkalmaz", "適用", "적용", "套用")
		.Add("REFII_F2_MIRROR_AUTOMATIC", "Automatic morphs", "Morphologie automatique", "Automatische Gestalt",
			"Aspetto automatico", "Aspecto automático", "Автоматическая внешность", "Automatyczny wygląd",
			"Automatický vzhled", "Automatikus külső", "外見の自動変化", "자동 외형 변화", "自動外貌變化")
		.Add("REFII_F2_MIRROR_AUTOMATIC_ON", "Turn automatic morphs off to customise",
			"Désactivez la morphologie automatique pour personnaliser", "Schalte die automatische Gestalt aus, um anzupassen",
			"Disattiva l'aspetto automatico per personalizzare", "Desactiva el aspecto automático para personalizar",
			"Отключите автоматическую внешность, чтобы настроить", "Wyłącz automatyczny wygląd, aby go dostosować",
			"Pro úpravy vypni automatický vzhled", "A testreszabáshoz kapcsold ki az automatikus külsőt",
			"カスタマイズするには外見の自動変化をオフにしてください", "사용자 지정하려면 자동 외형 변화를 끄십시오",
			"請關閉自動外貌變化以進行自訂")
		.Add("REFII_F2_MIRROR_DOG_SUBTITLE", "Shape your dog's appearance", "Façonnez l'apparence de votre chien",
			"Gestalte das Aussehen deines Hundes", "Modella l'aspetto del tuo cane", "Moldea el aspecto de tu perro",
			"Измените внешность своей собаки", "Kształtuj wygląd swojego psa", "Uprav vzhled svého psa",
			"Formáld a kutyád külsejét", "犬の外見を整える", "개의 외모를 다듬으십시오", "塑造您的狗的外貌")
		.Add("REFII_F2_MIRROR_DOG", "Dog", "Chien", "Hund", "Cane", "Perro", "Собака", "Pies", "Pes", "Kutya", "犬", "개", "狗")
		.Add("REFII_F2_MIRROR_HERO", "Hero", "Héros", "Held", "Eroe", "Héroe", "Герой", "Bohater", "Hrdina", "Hős",
			"ヒーロー", "영웅", "英雄")
		.Add("REFII_F2_DOG_BREED", "Breed", "Race", "Rasse", "Razza", "Raza", "Порода", "Rasa", "Plemeno", "Fajta", "犬種",
			"품종", "品種")
		.Add("REFII_F2_DOG_BREED_DEFAULT", "Default", "Par défaut", "Standard", "Predefinita", "Predeterminada",
			"Обычная", "Domyślna", "Výchozí", "Alapértelmezett", "デフォルト", "기본", "預設")
		.Add("REFII_F2_DOG_BREED_HUSKY", "Husky", "Husky", "Husky", "Husky", "Husky", "Хаски", "Husky", "Husky", "Husky",
			"ハスキー", "허스키", "哈士奇")
		.Add("REFII_F2_DOG_BREED_BLOODHOUND", "Bloodhound", "Saint-Hubert", "Bluthund", "Segugio di Sant'Uberto",
			"Sabueso", "Бладхаунд", "Posokowiec", "Bloodhound", "Véreb", "ブラッドハウンド", "블러드하운드", "尋血獵犬")
		.Add("REFII_F2_DOG_BREED_DALMATIAN", "Dalmatian", "Dalmatien", "Dalmatiner", "Dalmata", "Dálmata", "Далматинец",
			"Dalmatyńczyk", "Dalmatin", "Dalmata", "ダルメシアン", "달마티안", "大麥町")
		.Add("REFII_F2_DOG_BREED_OTHER", "Other", "Autre", "Andere", "Altro", "Otra", "Другая", "Inna", "Jiné", "Egyéb",
			"その他", "기타", "其他")
		.Add("REFII_F2_DOG_ALIGNMENT", "Alignment", "Alignement", "Gesinnung", "Allineamento", "Alineamiento",
			"Мировоззрение", "Charakter", "Přesvědčení", "Jellem", "善悪", "성향", "善惡傾向")
		.Add("REFII_F2_DOG_FOLLOW_HERO", "Follow hero", "Comme le héros", "Wie der Held", "Come l'eroe", "Como el héroe",
			"Как у героя", "Jak bohater", "Podle hrdiny", "Mint a hős", "ヒーローに従う", "영웅을 따름", "跟隨英雄")
		.Add("REFII_F2_DOG_CUSTOM", "Custom", "Personnalisé", "Eigene", "Personalizzato", "Personalizado", "Своё",
			"Własny", "Vlastní", "Egyéni", "カスタム", "사용자 지정", "自訂")
		.Add("REFII_F2_MIRROR_QUEST_DESCRIPTION", "A mirror stands in the Guild Cave. They say it shows you as you could be.",
			"Un miroir se dresse dans la Grotte de la Guilde. On dit qu'il vous montre tel que vous pourriez être.",
			"In der Gildenhöhle steht ein Spiegel. Man sagt, er zeigt dich so, wie du sein könntest.",
			"Nella Grotta della Gilda c'è uno specchio. Si dice che ti mostri come potresti essere.",
			"En la Cueva del Gremio hay un espejo. Dicen que te muestra como podrías ser.",
			"В пещере Гильдии стоит зеркало. Говорят, оно показывает, каким вы могли бы быть.",
			"W Jaskini Gildii stoi lustro. Mówią, że pokazuje cię takim, jakim mógłbyś być.",
			"V Jeskyni cechu stojí zrcadlo. Říká se, že ti ukáže, jaký bys mohl být.",
			"A Céh barlangjában áll egy tükör. Azt mondják, megmutatja, milyen lehetnél.",
			"ギルドの洞窟に鏡がある。そこには、なり得る自分の姿が映るという。",
			"길드 동굴에 거울이 하나 있습니다. 당신이 될 수 있는 모습을 보여 준다고 합니다.",
			"公會洞穴中立著一面鏡子。據說它能映照出您可能成為的模樣。")
		.Add("REFII_F2_MIRROR_QUEST_OBJECTIVE", "Look into Murgo's Mirror in the Guild Cave.",
			"Regardez dans le Miroir de Murgo, dans la Grotte de la Guilde.", "Schau in Murgos Spiegel in der Gildenhöhle.",
			"Guarda nello specchio di Murgo nella Grotta della Gilda.", "Mira en el espejo de Murgo, en la Cueva del Gremio.",
			"Загляните в Зеркало Мурго в пещере Гильдии.", "Spójrz w Lustro Murgo w Jaskini Gildii.",
			"Podívej se do Murgova zrcadla v Jeskyni cechu.", "Nézz bele Murgo tükrébe a Céh barlangjában.",
			"ギルドの洞窟でマーゴの鏡をのぞく。", "길드 동굴에서 머고의 거울을 들여다보십시오.", "在公會洞穴中望向摩戈之鏡。")
		// The Mirror's refusal to player two's plain henchman (Engine_MorphMirrorRuntime's use).
		.Add("REFII_F2_MIRROR_HENCHMAN", "Only a Hero can change their looks at the Mirror.",
			"Seul un Héros peut changer d'apparence devant le Miroir.",
			"Nur ein Held kann am Spiegel sein Aussehen ändern.",
			"Solo un Eroe può cambiare aspetto allo specchio.",
			"Solo un Héroe puede cambiar su aspecto en el espejo.",
			"Изменить внешность у Зеркала может только Герой.",
			"Tylko Bohater może zmienić wygląd przy Lustrze.",
			"Vzhled si u zrcadla může změnit jen Hrdina.",
			"Csak egy Hős változtathat a külsején a tükörnél.",
			"鏡で外見を変えられるのはヒーローだけです。",
			"거울에서 외형을 바꿀 수 있는 것은 영웅뿐입니다.",
			"只有英雄才能在鏡子前改變外貌。")
		// The character morphs page and the mirror's look rows: each row is REFII_F2_MORPH_ + the input's name
		// upper-cased (Engine_UiCharacterOptions.RowTitle), and the morality and purity captions.
		.Add("REFII_F2_MORPHS_PAGE", "Character - Morphs", "Personnage - Morphologie", "Charakter - Gestalt",
			"Personaggio - Aspetto", "Personaje - Aspecto", "Персонаж - Внешность", "Postać - Wygląd", "Postava - Vzhled",
			"Karakter - Külső", "キャラクター - 外見", "캐릭터 - 외형", "角色 - 外貌")
		.Add("REFII_F2_MORPHS", "Morphs", "Morphologie", "Gestalt", "Aspetto", "Aspecto", "Внешность", "Wygląd", "Vzhled",
			"Külső", "外見", "외형", "外貌")
		.Add("REFII_F2_MORPH_STRENGTH", "Strength", "Force", "Stärke", "Forza", "Fuerza", "Сила", "Siła", "Síla", "Erő",
			"筋力", "힘", "力量")
		.Add("REFII_F2_MORPH_SKILL", "Skill", "Adresse", "Geschick", "Abilità", "Destreza", "Ловкость", "Zręczność",
			"Obratnost", "Ügyesség", "技術", "기술", "技巧")
		.Add("REFII_F2_MORPH_WILL", "Will", "Volonté", "Wille", "Volontà", "Voluntad", "Воля", "Wola", "Vůle", "Akarat",
			"意志", "의지", "意志")
		.Add("REFII_F2_MORPH_FAT", "Weight", "Poids", "Gewicht", "Peso", "Peso", "Вес", "Waga", "Váha", "Testsúly", "体重",
			"체중", "體重")
		.Add("REFII_F2_MORPH_HEIGHT", "Height", "Taille", "Größe", "Altezza", "Altura", "Рост", "Wzrost", "Výška",
			"Magasság", "身長", "키", "身高")
		.Add("REFII_F2_MORPH_TAN", "Tan", "Bronzage", "Bräune", "Abbronzatura", "Bronceado", "Загар", "Opalenizna",
			"Opálení", "Barnaság", "日焼け", "태닝", "膚色曬痕")
		.Add("REFII_F2_MORPH_MORALITY", "Morality appearance", "Apparence morale", "Aussehen nach Moral",
			"Aspetto morale", "Aspecto moral", "Внешность по морали", "Wygląd moralności", "Vzhled podle morálky",
			"Erkölcs megjelenése", "善悪の外見", "선악 외형", "善惡外貌")
		.Add("REFII_F2_MORPH_PURITY", "Purity appearance", "Apparence de pureté", "Aussehen nach Reinheit",
			"Aspetto della purezza", "Aspecto de pureza", "Внешность по чистоте", "Wygląd czystości", "Vzhled podle čistoty",
			"Tisztaság megjelenése", "清廉さの外見", "순수 외형", "純淨外貌")
		.Add("REFII_F2_MORPH_AGE", "Age appearance", "Apparence de l'âge", "Aussehen nach Alter", "Aspetto dell'età",
			"Aspecto de edad", "Внешность по возрасту", "Wygląd wieku", "Vzhled podle věku", "Életkor megjelenése",
			"年齢の外見", "나이 외형", "年齡外貌")
		.Add("REFII_F2_MORPH_EVIL", "Evil", "Mauvais", "Böse", "Malvagio", "Malvado", "Злой", "Zły", "Zlý", "Gonosz", "悪",
			"악", "邪惡")
		.Add("REFII_F2_MORPH_GOOD", "Good", "Bon", "Gut", "Buono", "Bueno", "Добрый", "Dobry", "Dobrý", "Jó", "善", "선",
			"善良")
		.Add("REFII_F2_MORPH_NEUTRAL", "Neutral", "Neutre", "Neutral", "Neutrale", "Neutral", "Нейтральный", "Neutralny",
			"Neutrální", "Semleges", "中立", "중립", "中立")
		.Add("REFII_F2_MORPH_CORRUPT", "Corrupt", "Corrompu", "Verdorben", "Corrotto", "Corrupto", "Порочный",
			"Zepsuty", "Zkažený", "Romlott", "堕落", "타락", "墮落")
		.Add("REFII_F2_MORPH_PURE", "Pure", "Pur", "Rein", "Puro", "Puro", "Чистый", "Czysty", "Čistý", "Tiszta", "清廉",
			"순수", "純淨")
		.Add("REFII_F2_MORPH_PERCENT_GOOD", "{0}% good", "{0} % bon", "{0} % gut", "{0}% buono", "{0}% bueno",
			"{0}% добра", "{0}% dobra", "{0} % dobra", "{0}% jó", "善 {0}%", "선 {0}%", "善良 {0}%")
		.Add("REFII_F2_MORPH_PERCENT_PURE", "{0}% pure", "{0} % pur", "{0} % rein", "{0}% puro", "{0}% puro",
			"{0}% чистоты", "{0}% czystości", "{0} % čistoty", "{0}% tiszta", "清廉 {0}%", "순수 {0}%", "純淨 {0}%")
		// The co-op hero page's prompts on player two's side (Fable2PageProviders).
		.Add("REFII_F2_COOP_USE_HENCHMAN", "Use Henchman", "Utiliser un acolyte", "Gefolgsmann verwenden",
			"Usa scagnozzo", "Usar secuaz", "Взять помощника", "Użyj poplecznika", "Použít pomocníka", "Csatlós használata",
			"手下を使う", "부하 사용", "使用手下")
		.Add("REFII_F2_COOP_LOAD_HERO", "Load Hero", "Charger un héros", "Helden laden", "Carica eroe", "Cargar héroe",
			"Загрузить героя", "Wczytaj bohatera", "Načíst hrdinu", "Hős betöltése", "ヒーローをロード", "영웅 불러오기",
			"載入英雄")
		.Add("REFII_F2_COOP_SELECT_SAVE", "Select Save", "Choisir une sauvegarde", "Spielstand wählen",
			"Seleziona salvataggio", "Seleccionar partida", "Выбрать сохранение", "Wybierz zapis", "Vybrat uloženou pozici",
			"Mentés kiválasztása", "セーブデータを選択", "저장 파일 선택", "選擇存檔")
		// The property tips: a first home, and rented homes in need of repair (GameUiPropertyTips). The repair
		// notice is WORN_ONE or WORN_MANY, then STOPPED or STOP_AT, then VIA_MAP, joined by spaces.
		.Add("REFII_F2_PROPERTY_TIP_FIRST_HOME_TITLE", "Your First Home", "Votre première maison", "Dein erstes Zuhause",
			"La tua prima casa", "Tu primer hogar", "Ваш первый дом", "Twój pierwszy dom", "Tvůj první domov",
			"Az első otthonod", "初めてのマイホーム", "첫 번째 집", "您的第一個家")
		.Add("REFII_F2_PROPERTY_TIP_FIRST_HOME",
			"A home is yours to live in, or to rent out for gold every few minutes. Rented homes wear down each time rent is collected, and tenants stop paying at 0% condition. Check their condition and repair them from the World Map's Properties list.",
			"Une maison vous permet d'y vivre, ou de la louer pour toucher de l'or toutes les quelques minutes. Les maisons louées s'usent à chaque perception du loyer, et les locataires cessent de payer à 0 % d'état. Vérifiez leur état et réparez-les depuis la liste des propriétés de la carte du monde.",
			"In einem Zuhause kannst du wohnen oder es vermieten, um alle paar Minuten Gold zu erhalten. Vermietete Häuser nutzen sich bei jeder Mieteinnahme ab, und bei 0 % Zustand zahlen die Mieter nicht mehr. Prüfe ihren Zustand und repariere sie über die Immobilienliste der Weltkarte.",
			"Una casa è tua per viverci o per affittarla e ricevere oro ogni pochi minuti. Le case in affitto si consumano a ogni riscossione, e a 0% di condizioni gli inquilini smettono di pagare. Controlla le condizioni e ripara le case dall'elenco delle proprietà della mappa del mondo.",
			"Un hogar es tuyo para vivir en él o para alquilarlo y recibir oro cada pocos minutos. Las casas alquiladas se desgastan cada vez que se cobra el alquiler, y los inquilinos dejan de pagar al 0 % de estado. Comprueba su estado y repáralas desde la lista de propiedades del mapa del mundo.",
			"В доме можно жить или сдавать его, получая золото каждые несколько минут. Сдаваемые дома изнашиваются при каждом сборе платы, а при состоянии 0% жильцы перестают платить. Проверяйте их состояние и чините их в списке собственности на карте мира.",
			"W domu możesz mieszkać albo go wynająć i co kilka minut otrzymywać złoto. Wynajmowane domy zużywają się przy każdym pobraniu czynszu, a przy stanie 0% najemcy przestają płacić. Sprawdzaj ich stan i naprawiaj je z listy nieruchomości na mapie świata.",
			"V domově můžeš bydlet, nebo ho pronajmout a každých pár minut dostávat zlato. Pronajaté domy se při každém výběru nájmu opotřebují a při stavu 0 % nájemníci přestanou platit. Jejich stav kontroluj a opravuj je ze seznamu nemovitostí na mapě světa.",
			"Az otthonodban lakhatsz, vagy kiadhatod, és néhány percenként aranyat kapsz érte. A kiadott házak minden lakbérbeszedéskor kopnak, és 0% állapotnál a bérlők nem fizetnek tovább. Az állapotukat a világtérkép ingatlanlistájában ellenőrizheted, és ott is javíthatod őket.",
			"家は住むことも、数分ごとにゴールドを得るために貸し出すこともできます。貸し出した家は家賃を集めるたびに傷み、状態が 0% になると借り手は支払いをやめます。状態の確認と修理はワールドマップの不動産リストから行えます。",
			"집은 직접 살 수도 있고, 몇 분마다 골드를 받도록 임대할 수도 있습니다. 임대한 집은 임대료를 받을 때마다 낡으며, 상태가 0%가 되면 세입자가 임대료를 내지 않습니다. 월드 맵의 부동산 목록에서 상태를 확인하고 수리하십시오.",
			"家可以自住，也可以出租，每隔幾分鐘就能收取金幣。出租的房屋每次收租都會損耗，狀態降到 0% 時房客就會停止付租。請從世界地圖的房產清單檢查狀態並進行修繕。")
		.Add("REFII_F2_PROPERTY_TIP_REPAIRS_TITLE", "Repairs Needed", "Réparations nécessaires", "Reparaturen nötig",
			"Riparazioni necessarie", "Reparaciones necesarias", "Требуется ремонт", "Potrzebne naprawy", "Nutné opravy",
			"Javítás szükséges", "修理が必要です", "수리 필요", "需要修繕")
		.Add("REFII_F2_PROPERTY_TIP_WORN_ONE", "{0} is at {1}% condition.", "{0} est à {1} % d'état.",
			"{0} ist bei {1} % Zustand.", "{0} è al {1}% delle condizioni.", "{0} está al {1} % de estado.",
			"Состояние {0}: {1}%.", "Stan {0}: {1}%.", "{0} je ve stavu {1} %.", "{0} állapota {1}%.",
			"{0} の状態は {1}% です。", "{0}의 상태는 {1}%입니다.", "{0} 的狀態為 {1}%。")
		.Add("REFII_F2_PROPERTY_TIP_WORN_MANY", "{0} of your rented homes need repairs; {1} is at {2}%.",
			"{0} de vos maisons louées ont besoin de réparations ; {1} est à {2} %.",
			"{0} deiner vermieteten Häuser müssen repariert werden; {1} ist bei {2} %.",
			"{0} delle tue case in affitto hanno bisogno di riparazioni; {1} è al {2}%.",
			"{0} de tus casas alquiladas necesitan reparaciones; {1} está al {2} %.",
			"Ремонт нужен сдаваемым домам: {0}; состояние {1}: {2}%.",
			"Wynajmowane domy wymagające naprawy: {0}; stan {1}: {2}%.",
			"Pronajaté domy, které potřebují opravu: {0}; {1} je na {2} %.",
			"Javításra szoruló kiadott házaid: {0}; {1} állapota {2}%.",
			"貸し出している家のうち {0} 軒に修理が必要です。{1} は {2}% です。",
			"임대한 집 {0}채에 수리가 필요합니다. {1}의 상태는 {2}%입니다.",
			"您出租的房屋中有 {0} 間需要修繕；{1} 的狀態為 {2}%。")
		.Add("REFII_F2_PROPERTY_TIP_STOPPED", "Its tenants have stopped paying rent.",
			"Ses locataires ont cessé de payer le loyer.", "Die Mieter zahlen keine Miete mehr.",
			"I suoi inquilini hanno smesso di pagare l'affitto.", "Sus inquilinos han dejado de pagar el alquiler.",
			"Жильцы перестали платить.", "Najemcy przestali płacić czynsz.", "Nájemníci přestali platit nájem.",
			"A bérlők már nem fizetnek lakbért.", "借り手は家賃の支払いをやめています。", "세입자가 임대료를 내지 않고 있습니다.",
			"房客已停止付租。")
		.Add("REFII_F2_PROPERTY_TIP_STOP_AT", "Tenants stop paying rent at 0%.",
			"Les locataires cessent de payer le loyer à 0 %.", "Bei 0 % zahlen die Mieter keine Miete mehr.",
			"A 0% gli inquilini smettono di pagare l'affitto.", "Al 0 % los inquilinos dejan de pagar el alquiler.",
			"При 0% жильцы перестают платить.", "Przy 0% najemcy przestają płacić czynsz.",
			"Při 0 % nájemníci přestanou platit nájem.", "0%-nál a bérlők nem fizetnek tovább lakbért.",
			"状態が 0% になると借り手は家賃の支払いをやめます。", "상태가 0%가 되면 세입자가 임대료를 내지 않습니다.",
			"狀態降到 0% 時房客會停止付租。")
		.Add("REFII_F2_PROPERTY_TIP_VIA_MAP", "You can repair houses via the map.",
			"Vous pouvez réparer les maisons depuis la carte.", "Du kannst Häuser über die Karte reparieren.",
			"Puoi riparare le case dalla mappa.", "Puedes reparar las casas desde el mapa.",
			"Чинить дома можно через карту.", "Domy możesz naprawiać z poziomu mapy.", "Domy můžeš opravovat přes mapu.",
			"A házakat a térképen keresztül javíthatod.", "家はマップから修理できます。", "집은 지도에서 수리할 수 있습니다.",
			"您可以透過地圖修繕房屋。")
		.Add("REFII_F2_PROPERTY_TIP_FOR_PLAYER", "{0}: {1}", "{0} : {1}", "{0}: {1}", "{0}: {1}", "{0}: {1}", "{0}: {1}",
			"{0}: {1}", "{0}: {1}", "{0}: {1}", "{0}: {1}", "{0}: {1}", "{0}：{1}")
		// Archon's Toolbox's part of the "Mods in this save" notice (Engine_ArchonToolbox.NoticeText); {0} is the
		// toolbox's name, which stays as it is.
		.Add("REFII_F2_ARCHON_MADE_WITH_THESE", "Made with these {0} mods:", "Créée avec ces mods de {0} :",
			"Erstellt mit diesen {0}-Mods:", "Creato con queste mod di {0}:", "Creada con estos mods de {0}:",
			"Сделано с этими модами {0}:", "Utworzono z tymi modami {0}:", "Vytvořeno s těmito módy {0}:",
			"Ezekkel a(z) {0}-modokkal készült:", "次の {0} MOD で作成:", "다음 {0} 모드로 만들어짐:", "以下列 {0} 模組建立：")
		.Add("REFII_F2_ARCHON_MADE_WITH", "Made with {0} applied.", "Créée avec {0} appliqué.",
			"Erstellt mit angewendetem {0}.", "Creato con {0} applicato.", "Creada con {0} aplicado.",
			"Сделано с установленным {0}.", "Utworzono z zastosowanym {0}.", "Vytvořeno s nainstalovaným {0}.",
			"A(z) {0} alkalmazásával készült.", "{0} を適用した状態で作成。", "{0}을(를) 적용한 상태로 만들어짐.",
			"在套用 {0} 的狀態下建立。")
		.Add("REFII_F2_ARCHON_NOT_PRESENT", " — {0} not present", " — {0} absent", " — {0} nicht vorhanden",
			" — {0} non presente", " — {0} no está presente", " — {0} отсутствует", " — brak {0}", " — {0} není k dispozici",
			" — {0} nincs jelen", " — {0} がありません", " — {0} 없음", " — 未安裝 {0}")
		.Add("REFII_F2_ARCHON_NOT_ENABLED", " — not enabled in {0}", " — non activé dans {0}", " — in {0} nicht aktiviert",
			" — non attiva in {0}", " — no activado en {0}", " — не включён в {0}", " — niewłączony w {0}",
			" — není zapnutý v {0}", " — nincs bekapcsolva itt: {0}", " — {0} で無効", " — {0}에서 사용 안 함",
			" — 未在 {0} 中啟用")
		.Add("REFII_F2_ARCHON_NOT_APPLIED",
			"{0} is not applied to this install. The mod manager and its mods' state stay inside the save as they were; apply {0} to this install to manage them.",
			"{0} n'est pas appliqué à cette installation. Le gestionnaire de mods et l'état de ses mods restent dans la sauvegarde tels quels ; appliquez {0} à cette installation pour les gérer.",
			"{0} ist auf diese Installation nicht angewendet. Der Mod-Manager und der Zustand seiner Mods bleiben unverändert im Spielstand; wende {0} auf diese Installation an, um sie zu verwalten.",
			"{0} non è applicato a questa installazione. Il gestore delle mod e lo stato delle sue mod restano nel salvataggio così com'erano; applica {0} a questa installazione per gestirle.",
			"{0} no está aplicado a esta instalación. El gestor de mods y el estado de sus mods se quedan en la partida tal como estaban; aplica {0} a esta instalación para gestionarlos.",
			"{0} не установлен в этой копии игры. Менеджер модов и состояние его модов остаются в сохранении без изменений; установите {0}, чтобы управлять ими.",
			"{0} nie jest zastosowany w tej instalacji. Menedżer modów i stan jego modów pozostają w zapisie bez zmian; zastosuj {0} w tej instalacji, aby nimi zarządzać.",
			"{0} není v této instalaci použit. Správce módů a stav jeho módů zůstávají v uložené pozici beze změny; chceš-li je spravovat, použij {0} v této instalaci.",
			"A(z) {0} nincs alkalmazva ebben a telepítésben. A modkezelő és modjainak állapota változatlanul a mentésben marad; a kezelésükhöz alkalmazd a(z) {0} eszközt ebben a telepítésben.",
			"{0} はこのインストールに適用されていません。MOD マネージャーとその MOD の状態はセーブデータ内にそのまま残ります。管理するにはこのインストールに {0} を適用してください。",
			"{0}이(가) 이 설치본에 적용되어 있지 않습니다. 모드 관리자와 그 모드의 상태는 저장 파일 안에 그대로 남습니다. 관리하려면 이 설치본에 {0}을(를) 적용하십시오.",
			"此安裝未套用 {0}。模組管理員及其模組的狀態會原封不動地保留在存檔中；請在此安裝套用 {0} 以管理它們。")
		.Add("REFII_F2_ARCHON_STATE_KEPT",
			"A mod not enabled keeps its state inside the save; the mod manager will ask about mods whose files are gone.",
			"Un mod non activé conserve son état dans la sauvegarde ; le gestionnaire de mods posera la question pour les mods dont les fichiers ont disparu.",
			"Ein nicht aktivierter Mod behält seinen Zustand im Spielstand; der Mod-Manager fragt nach Mods, deren Dateien fehlen.",
			"Una mod non attiva conserva il suo stato nel salvataggio; il gestore delle mod chiederà delle mod i cui file sono spariti.",
			"Un mod no activado conserva su estado en la partida; el gestor de mods preguntará por los mods cuyos archivos ya no están.",
			"Невключённый мод сохраняет своё состояние в сохранении; менеджер модов спросит о модах, файлы которых пропали.",
			"Niewłączony mod zachowuje swój stan w zapisie; menedżer modów zapyta o mody, których pliki zniknęły.",
			"Nezapnutý mód si v uložené pozici ponechá svůj stav; správce módů se zeptá na módy, jejichž soubory chybí.",
			"Egy be nem kapcsolt mod megőrzi az állapotát a mentésben; a modkezelő rákérdez azokra a modokra, amelyeknek a fájljai eltűntek.",
			"無効な MOD はセーブデータ内に状態を保持します。ファイルがなくなった MOD については MOD マネージャーが確認します。",
			"사용하지 않는 모드는 저장 파일 안에 상태를 유지합니다. 파일이 사라진 모드는 모드 관리자가 확인을 요청합니다.",
			"未啟用的模組會在存檔中保留其狀態；對於檔案已遺失的模組，模組管理員會詢問您。");

	/// <summary>
	/// Fable 3's own words: the PC layout's Game Settings tabs and the defaults prompt (the 360 has
	/// neither); its PC settings pages otherwise say the shell's (<see cref="Shared"/>). The friends
	/// channel's and the chat channel's captions, which their .bgf draws as art and the text bank has
	/// no line for.
	/// </summary>
	public static readonly Table Fable3 = new Table()
		// Another player's card (Fable3GamerCard): its Join Game / Invite to Game rows and their outcomes, Fable 2's
		// card's wording; Join Game is the title's own TEXT_GUI_ORB_JOIN_GAME where its text has it.
		.Add("REFII_F3_CARD_JOIN_GAME",
			"Join Game",
			"Rejoindre la partie",
			"Spiel beitreten",
			"Unisciti alla partita",
			"Unirse a la partida",
			"Присоединиться к игре",
			"Dołącz do gry",
			"Připojit se ke hře",
			"Csatlakozás a játékhoz",
			"ゲームに参加",
			"게임 참가",
			"加入遊戲")
		.Add("REFII_F3_CARD_INVITE_TO_GAME",
			"Invite to Game",
			"Inviter dans la partie",
			"Zum Spiel einladen",
			"Invita alla partita",
			"Invitar a la partida",
			"Пригласить в игру",
			"Zaproś do gry",
			"Pozvat do hry",
			"Meghívás a játékba",
			"ゲームに招待",
			"게임에 초대",
			"邀請加入遊戲")
		.Add("REFII_F3_CARD_JOIN_WARNING",
			"Joining leaves this one, and anything you have not saved is lost.",
			"Vous quitterez celle-ci et tout ce qui n'a pas été sauvegardé sera perdu.",
			"Du verlässt damit dieses Spiel, und alles nicht Gespeicherte geht verloren.",
			"Lascerai questa partita e tutto ciò che non hai salvato andrà perso.",
			"Saldrás de esta y se perderá todo lo que no hayas guardado.",
			"Вы покинете эту игру, и всё несохранённое будет потеряно.",
			"Opuścisz tę grę, a wszystko, czego nie zapisano, przepadnie.",
			"Tuto hru opustíš a vše neuložené bude ztraceno.",
			"Ezt a játékot elhagyod, és minden, amit nem mentettél, elvész.",
			"このゲームを終了し、セーブしていない内容は失われます。",
			"이 게임에서 나가게 되며 저장하지 않은 내용은 사라집니다.",
			"您將離開目前的遊戲，尚未儲存的進度將會遺失。")
		.Add("REFII_F3_CARD_JOINING",
			"Joining {0}'s game. It loads when the host answers.",
			"Connexion à la partie de {0}. Elle se chargera quand l'hôte aura répondu.",
			"Beitritt zum Spiel von {0}. Es wird geladen, sobald der Host antwortet.",
			"Accesso alla partita di {0}. Verrà caricata quando l'host risponderà.",
			"Uniéndote a la partida de {0}. Se cargará cuando el anfitrión responda.",
			"Подключение к игре {0}. Она загрузится, когда хост ответит.",
			"Dołączanie do gry gracza {0}. Wczyta się, gdy gospodarz odpowie.",
			"Připojování ke hře hráče {0}. Načte se, až hostitel odpoví.",
			"Csatlakozás {0} játékához. Akkor töltődik be, amikor a házigazda válaszol.",
			"{0} のゲームに参加しています。ホストが応答するとロードされます。",
			"{0} 님의 게임에 참가하는 중입니다. 호스트가 응답하면 불러옵니다.",
			"正在加入 {0} 的遊戲。主持人回應後即會載入。")
		.Add("REFII_F3_CARD_NOT_JOINED",
			"{0}'s game could not be joined right now.",
			"Impossible de rejoindre la partie de {0} pour le moment.",
			"Dem Spiel von {0} konnte gerade nicht beigetreten werden.",
			"Impossibile unirsi alla partita di {0} in questo momento.",
			"No se ha podido unir a la partida de {0} ahora.",
			"Сейчас не удалось присоединиться к игре {0}.",
			"Nie udało się teraz dołączyć do gry gracza {0}.",
			"Ke hře hráče {0} se teď nepodařilo připojit.",
			"{0} játékához most nem sikerült csatlakozni.",
			"現在、{0} のゲームに参加できませんでした。",
			"지금은 {0} 님의 게임에 참가할 수 없습니다.",
			"目前無法加入 {0} 的遊戲。")
		.Add("REFII_F3_CARD_INVITED",
			"Invitation sent to {0}.",
			"Invitation envoyée à {0}.",
			"Einladung an {0} gesendet.",
			"Invito inviato a {0}.",
			"Invitación enviada a {0}.",
			"Приглашение отправлено игроку {0}.",
			"Wysłano zaproszenie do gracza {0}.",
			"Pozvánka odeslána hráči {0}.",
			"Meghívó elküldve: {0}.",
			"{0} に招待を送信しました。",
			"{0} 님에게 초대를 보냈습니다.",
			"已向 {0} 送出邀請。")
		.Add("REFII_F3_CARD_NOT_INVITED",
			"{0} could not be invited right now.",
			"Impossible d'inviter {0} pour le moment.",
			"{0} konnte gerade nicht eingeladen werden.",
			"Impossibile invitare {0} in questo momento.",
			"No se ha podido invitar a {0} ahora.",
			"Сейчас не удалось пригласить игрока {0}.",
			"Nie udało się teraz zaprosić gracza {0}.",
			"Hráče {0} teď nebylo možné pozvat.",
			"{0} most nem hívható meg.",
			"現在、{0} を招待できませんでした。",
			"지금은 {0} 님을 초대할 수 없습니다.",
			"目前無法邀請 {0}。")
		.Add("REFII_F3_TAB_DISPLAY", "Display", "Affichage", "Anzeige", "Schermo", "Pantalla", "Экран", "Obraz",
			"Zobrazení", "Megjelenítés", "ディスプレイ", "디스플레이", "顯示")
		.Add("REFII_F3_TAB_CONTROLLER", "Controller", "Manette", "Controller", "Controller", "Mando", "Контроллер",
			"Kontroler", "Ovladač", "Kontroller", "コントローラー", "컨트롤러", "控制器")
		.Add("REFII_F3_TAB_AUDIO", "Audio", "Audio", "Audio", "Audio", "Audio", "Звук", "Dźwięk", "Zvuk", "Hang",
			"オーディオ", "오디오", "音訊")
		.Add("REFII_F3_TAB_MISC", "Misc", "Divers", "Sonstiges", "Varie", "Varios", "Разное", "Różne", "Různé",
			"Egyéb", "その他", "기타", "其他")
		.Add("REFII_F3_DEFAULTS", "Defaults", "Par défaut", "Standard", "Predefinite", "Predeterminado",
			"По умолчанию", "Domyślne", "Výchozí", "Alapértelmezés", "初期設定", "기본값", "預設值")
		// New Game at the save limit, "Replace a save" (Fable3Options.SaveReplace.cs): Fable 2's own words for its replace.
		.Add("REFII_F3_SAVES_REPLACE_A_SAVE",
			"Replace a save",
			"Remplacer une sauvegarde",
			"Einen Spielstand ersetzen",
			"Sostituisci un salvataggio",
			"Sustituir una partida guardada",
			"Заменить сохранение",
			"Zastąp zapis",
			"Nahradit uloženou hru",
			"Mentés lecserélése",
			"セーブデータを置き換える",
			"저장 게임 교체",
			"取代存檔")
		.Add("REFII_F3_SAVES_REPLACE",
			"Replace",
			"Remplacer",
			"Ersetzen",
			"Sostituisci",
			"Sustituir",
			"Заменить",
			"Zastąp",
			"Nahradit",
			"Lecserélés",
			"置き換える",
			"교체",
			"取代")
		.Add("REFII_F3_SAVES_CHOOSE_ONE",
			"Choose a save to replace",
			"Choisissez une sauvegarde à remplacer",
			"Wähle einen Spielstand zum Ersetzen",
			"Scegli un salvataggio da sostituire",
			"Elige una partida guardada para sustituirla",
			"Выберите сохранение для замены",
			"Wybierz zapis do zastąpienia",
			"Vyber uloženou hru, kterou chceš nahradit",
			"Válaszd ki a lecserélendő mentést",
			"置き換えるセーブデータを選んでください",
			"교체할 저장 게임을 선택하십시오",
			"選擇要取代的存檔")
		.Add("REFII_F3_SAVES_CHOOSE_MANY",
			"Choose {0} saves to replace",
			"Choisissez {0} sauvegardes à remplacer",
			"Wähle {0} Spielstände zum Ersetzen",
			"Scegli {0} salvataggi da sostituire",
			"Elige {0} partidas guardadas para sustituirlas",
			"Выберите сохранения для замены: {0}",
			"Wybierz zapisy do zastąpienia: {0}",
			"Vyber uložené hry k nahrazení: {0}",
			"Válaszd ki a lecserélendő mentéseket: {0}",
			"置き換えるセーブデータを {0} 個選んでください",
			"교체할 저장 게임을 {0}개 선택하십시오",
			"選擇 {0} 個要取代的存檔")
		.Add("REFII_F3_SAVES_MORE_TO_CHOOSE",
			"{0} more to choose",
			"Encore {0} à choisir",
			"Noch {0} auszuwählen",
			"Ancora {0} da scegliere",
			"Faltan {0} por elegir",
			"Осталось выбрать: {0}",
			"Pozostało do wybrania: {0}",
			"Zbývá vybrat: {0}",
			"Még {0} választandó",
			"あと {0} 個選んでください",
			"{0}개 더 선택하십시오",
			"還要選擇 {0} 個")
		.Add("REFII_F3_SAVES_CONFIRM_ONE",
			"Replace {0}? It will be kept in Older saves.",
			"Remplacer {0} ? Elle sera conservée dans Anciennes sauvegardes.",
			"{0} ersetzen? Er wird unter Ältere Spielstände aufbewahrt.",
			"Sostituire {0}? Sarà conservato in Salvataggi precedenti.",
			"¿Sustituir {0}? Se conservará en Partidas anteriores.",
			"Заменить {0}? Оно будет храниться в папке «Старые сохранения».",
			"Zastąpić {0}? Zapis zostanie zachowany w folderze Starsze zapisy.",
			"Nahradit {0}? Uloží se do složky Starší uložené hry.",
			"Lecseréled: {0}? A Régebbi mentések között megmarad.",
			"{0} を置き換えますか？「古いセーブデータ」に保管されます。",
			"{0}을(를) 교체하시겠습니까? 이전 저장 게임에 보관됩니다.",
			"要取代 {0} 嗎？它會保留在「較舊的存檔」中。")
		.Add("REFII_F3_SAVES_CONFIRM_MANY",
			"Replace these saves? They will be kept in Older saves.\n{0}",
			"Remplacer ces sauvegardes ? Elles seront conservées dans Anciennes sauvegardes.\n{0}",
			"Diese Spielstände ersetzen? Sie werden unter Ältere Spielstände aufbewahrt.\n{0}",
			"Sostituire questi salvataggi? Saranno conservati in Salvataggi precedenti.\n{0}",
			"¿Sustituir estas partidas guardadas? Se conservarán en Partidas anteriores.\n{0}",
			"Заменить эти сохранения? Они будут храниться в папке «Старые сохранения».\n{0}",
			"Zastąpić te zapisy? Zostaną zachowane w folderze Starsze zapisy.\n{0}",
			"Nahradit tyto uložené hry? Uloží se do složky Starší uložené hry.\n{0}",
			"Lecseréled ezeket a mentéseket? A Régebbi mentések között megmaradnak.\n{0}",
			"これらのセーブデータを置き換えますか？「古いセーブデータ」に保管されます。\n{0}",
			"이 저장 게임들을 교체하시겠습니까? 이전 저장 게임에 보관됩니다.\n{0}",
			"要取代這些存檔嗎？它們會保留在「較舊的存檔」中。\n{0}")
		.Add("REFII_F3_SAVES_SET_ASIDE_FAILED",
			"The save could not be set aside, so no new game was started:\n{0}",
			"La sauvegarde n'a pas pu être mise de côté ; aucune nouvelle partie n'a été lancée :\n{0}",
			"Der Spielstand konnte nicht beiseitegelegt werden, daher wurde kein neues Spiel gestartet:\n{0}",
			"Impossibile mettere da parte il salvataggio, quindi non è stata avviata una nuova partita:\n{0}",
			"No se pudo apartar la partida guardada, así que no se ha empezado una partida nueva:\n{0}",
			"Не удалось отложить сохранение, поэтому новая игра не начата:\n{0}",
			"Nie udało się odłożyć zapisu, więc nowa gra nie została rozpoczęta:\n{0}",
			"Uloženou hru nebylo možné odložit, nová hra proto nezačala:\n{0}",
			"A mentést nem sikerült félretenni, ezért nem indult új játék:\n{0}",
			"セーブデータを移動できなかったため、新しいゲームは開始されませんでした:\n{0}",
			"저장 게임을 옮길 수 없어서 새 게임을 시작하지 않았습니다:\n{0}",
			"無法移開存檔，因此未開始新遊戲：\n{0}")
		// A save whose header names none: its package's number, HeroNNN as save NNN+1.
		.Add("REFII_F3_SAVES_SAVE_N",
			"Save {0}",
			"Sauvegarde {0}",
			"Spielstand {0}",
			"Salvataggio {0}",
			"Partida guardada {0}",
			"Сохранение {0}",
			"Zapis {0}",
			"Uložená hra {0}",
			"{0}. mentés",
			"セーブデータ {0}",
			"저장 게임 {0}",
			"存檔 {0}")
		.Add("REFII_F3_FRIENDS_CHANNEL", "Friends Channel", "Canal des amis", "Freundekanal", "Canale amici",
			"Canal de amigos", "Канал друзей", "Kanał znajomych", "Kanál přátel", "Barátok csatorna", "フレンドチャンネル",
			"친구 채널", "好友頻道")
		.Add("REFII_F3_JOIN_PARTY", "Join a Party", "Rejoindre un groupe", "Party beitreten", "Unisciti a un party",
			"Unirse a un grupo", "Присоединиться к команде", "Dołącz do imprezy", "Připojit se k partě",
			"Csatlakozás partihoz", "パーティーに参加", "파티 참가", "加入派對")
		.Add("REFII_F3_INVITE_PARTY", "Invite into Party", "Inviter dans le groupe", "Zur Party einladen",
			"Invita nel party", "Invitar al grupo", "Пригласить в команду", "Zaproś na imprezę", "Pozvat do party",
			"Meghívás partiba", "パーティーに招待", "파티에 초대", "邀請加入派對")
		.Add("REFII_F3_CHAT_CHANNEL", "Chat Channel", "Canal de discussion", "Chatkanal", "Canale chat",
			"Canal de chat", "Голосовой канал", "Kanał czatu", "Kanál chatu", "Csevegőcsatorna", "チャットチャンネル",
			"채팅 채널", "聊天頻道")
		.Add("REFII_F3_CHAT_MUTE", "Mute", "Muet", "Stumm", "Muto", "Silenciar", "Без звука", "Wycisz", "Ztlumit",
			"Némítás", "ミュート", "음소거", "靜音")
		.Add("REFII_F3_CHAT_CURRENT", "Currently set to:", "Réglage actuel :", "Aktuelle Einstellung:",
			"Impostazione attuale:", "Ajuste actual:", "Сейчас выбрано:", "Obecne ustawienie:", "Aktuální nastavení:",
			"Jelenlegi beállítás:", "現在の設定:", "현재 설정:", "目前設定：")
		.Add("REFII_F3_COOP_SCREEN", "Local Co-op Screen", "Écran du co-op local", "Bildschirm im lokalen Koop",
			"Schermo co-op locale", "Pantalla del cooperativo local", "Экран локального кооператива",
			"Ekran lokalnej kooperacji", "Obrazovka místní kooperace", "Helyi kooperatív képernyő",
			"ローカル協力プレイの画面", "로컬 협동 화면", "本機合作畫面")
		.Add("REFII_F3_COOP_MODE_SHARED", "Shared Screen", "Écran partagé", "Geteilter Bildschirm", "Schermo condiviso",
			"Pantalla compartida", "Общий экран", "Wspólny ekran", "Sdílená obrazovka", "Közös képernyő", "共有画面",
			"공유 화면", "共用畫面")
		.Add("REFII_F3_COOP_MODE_SIDE", "Split Screen: Side by Side", "Écran scindé : côte à côte",
			"Geteilter Bildschirm: nebeneinander", "Schermo diviso: affiancato", "Pantalla dividida: lado a lado",
			"Разделённый экран: рядом", "Podzielony ekran: obok siebie", "Rozdělená obrazovka: vedle sebe",
			"Osztott képernyő: egymás mellett", "画面分割: 左右", "화면 분할: 좌우", "分割畫面：左右")
		.Add("REFII_F3_COOP_MODE_STACKED", "Split Screen: Top and Bottom", "Écran scindé : haut et bas",
			"Geteilter Bildschirm: oben und unten", "Schermo diviso: sopra e sotto", "Pantalla dividida: arriba y abajo",
			"Разделённый экран: сверху и снизу", "Podzielony ekran: góra i dół", "Rozdělená obrazovka: nahoře a dole",
			"Osztott képernyő: alul és felül", "画面分割: 上下", "화면 분할: 위아래", "分割畫面：上下")
		.Add("REFII_F3_COOP_MODE_HYBRID_SIDE", "Split When Apart: Side by Side", "Scission à distance : côte à côte",
			"Teilen bei Abstand: nebeneinander", "Dividi se lontani: affiancato", "Dividir al separarse: lado a lado",
			"Делить при удалении: рядом", "Dziel przy oddaleniu: obok siebie", "Dělit při vzdálení: vedle sebe",
			"Osztás távolodáskor: egymás mellett", "離れたら分割: 左右", "멀어지면 분할: 좌우", "分開時分割：左右")
		.Add("REFII_F3_COOP_MODE_HYBRID_STACKED", "Split When Apart: Top and Bottom", "Scission à distance : haut et bas",
			"Teilen bei Abstand: oben und unten", "Dividi se lontani: sopra e sotto", "Dividir al separarse: arriba y abajo",
			"Делить при удалении: сверху и снизу", "Dziel przy oddaleniu: góra i dół", "Dělit při vzdálení: nahoře a dole",
			"Osztás távolodáskor: alul és felül", "離れたら分割: 上下", "멀어지면 분할: 위아래", "分開時分割：上下");
}
