// The installer of Progression Reimagined: one window, one button. It needs no administrator and writes only into the user's
// own folder: the mod into %APPDATA%\.progression-reimagined, and the version into the launchers that are there.
// What it writes for whom: see Work.Launchers. Built by tools/installer/build.sh; the pictures and the versions lie inside.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.6.1", FrameworkDisplayName = ".NET Framework 4.6.1")]

class Problem : Exception { public Problem(string text) : base(text) { } }

static class Text {
	public static readonly bool Es = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es";
	public static string T(string spanish, string english) { return Es ? spanish : english; }
}

class Launcher { public string Name, Step; public Action Put; public bool Wanted = true; }

class Work {
	public const string Name = "Progression Reimagined", Repo = "bambonks32-cpu/progression-reimagined", Site = "https://github.com/" + Repo;
	const string Minecraft = "26.1.2", Loader = "0.20.1", Id = "progression-reimagined";
	static readonly UTF8Encoding Plain = new UTF8Encoding(false);
	static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };

	readonly string data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
	public readonly string Folder, Game;
	public readonly List<Launcher> Launchers = new List<Launcher>();
	public string Jar, Pack;
	public string Newest { get { return Jar == null ? null : Regex.Match(Jar, @"[0-9.]+[0-9]").Value; } }
	public long Size { get { return size; } }
	/** 0 looking, 1 downloading, 2 checking, 3 the launchers, 4 done. */
	public int Stage;
	string url, sha256; long size;

	public Work() {
		Folder = Path.Combine(data, ".progression-reimagined");
		Game = Path.Combine(data, ".minecraft");
		Find();
	}

	// ---- the launchers of this computer ----
	void Find() {
		bool tl = Directory.Exists(Path.Combine(data, ".tlauncher")) || File.Exists(Path.Combine(Game, "TlauncherProfiles.json"));
		var profiles = new[] { "launcher_profiles.json", "launcher_profiles_microsoft_store.json" }.Select(f => Path.Combine(Game, f)).Where(File.Exists).ToList();
		string pick = Text.T("elige la versión «" + Name + "»", "pick the version “" + Name + "”");
		if (tl) Launchers.Add(new Launcher { Name = "TLauncher", Step = pick, Put = () => { foreach (string at in TlFolders()) Version(at, Name, "tlauncher.json"); } });
		if (Directory.Exists(Game) && (!tl || profiles.Count > 0)) {
			// SKLauncher works with the official launcher's files, and most small ones read its versions folder
			Launchers.Add(new Launcher {
				Name = Text.T("Minecraft Launcher, SKLauncher, Launcher Fénix", "Minecraft Launcher, SKLauncher, Launcher Fénix"),
				Step = pick, Put = () => { Version(Game, tl ? Id + "-official" : Name, "official.json"); foreach (string file in profiles) Profile(file, tl ? Id + "-official" : Name); }
			});
		}
		foreach (string app in new[] { "PrismLauncher", "PolyMC", "MultiMC" }) {
			string root = Path.Combine(data, app), list = Instances(root, app);
			if (list != null) { string a = app; Launchers.Add(new Launcher { Name = a, Step = Text.T("abre la instancia «" + Name + "»", "open the instance “" + Name + "”"), Put = () => Instance(root, list) }); }
		}
		foreach (var app in new Dictionary<string, string> { { "ModrinthApp", "Modrinth App" }, { "com.modrinth.theseus", "Modrinth App" }, { "ATLauncher", "ATLauncher" }, { "gdlauncher_carbon", "GDLauncher" } })
			if (Directory.Exists(Path.Combine(data, app.Key)) && Launchers.All(l => l.Name != app.Value))
				Launchers.Add(new Launcher { Name = app.Value, Step = Text.T("importa el archivo «" + Name + ".mrpack» de tu escritorio", "import the file “" + Name + ".mrpack” on your desktop"), Put = () => MakePack() });
	}

	/** TLauncher can keep its games in another folder. */
	IEnumerable<string> TlFolders() {
		var all = new List<string> { Game };
		string settings = Path.Combine(data, ".tlauncher", "tlauncher-2.0.properties");
		if (File.Exists(settings)) foreach (string line in File.ReadAllLines(settings))
			if (line.StartsWith("minecraft.gamedir=")) {
				string other = Regex.Replace(line.Substring(18), @"\\(.)", "$1");
				if (Directory.Exists(other) && !all.Contains(other)) all.Add(other);
			}
		return all;
	}

	static string Instances(string root, string app) {
		if (!Directory.Exists(root)) return null;
		string list = Path.Combine(root, "instances"), settings = Path.Combine(root, app.ToLowerInvariant() + ".cfg");
		if (File.Exists(settings)) foreach (string line in File.ReadAllLines(settings))
			if (line.StartsWith("InstanceDir=")) { string at = line.Substring(12).Trim('"', ' '); if (at != "") list = Path.IsPathRooted(at) ? at : Path.Combine(root, at); }
		return Directory.Exists(list) ? list : null;
	}

	static void Write(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(file)); File.WriteAllText(file, text, Plain); }

	/** What the first installer (a .bat) called it. */
	void Former() { string old = Path.Combine(Game, "versions", Id + "-launcher-oficial"); try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch (Exception) { } }

	void Version(string game, string id, string inside) {
		string text = new StreamReader(Inside(inside), Encoding.UTF8).ReadToEnd().Replace("@ID@", id).Replace("@GAMEDIR@", Folder.Replace('\\', '/'));
		Write(Path.Combine(game, "versions", id, id + ".json"), text);
	}

	void Profile(string file, string id) {
		var all = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
		if (all == null) return;
		object there; var profiles = all.TryGetValue("profiles", out there) ? there as Dictionary<string, object> : null;
		if (profiles == null) all["profiles"] = profiles = new Dictionary<string, object>();
		string now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
		profiles[Id] = new Dictionary<string, object> { { "name", Name }, { "type", "custom" }, { "created", now }, { "lastUsed", now }, { "lastVersionId", id }, { "gameDir", Folder }, { "javaArgs", "-Xmx4G" },
			{ "icon", "data:image/png;base64," + Convert.ToBase64String(Bytes("icon.png")) } };
		string old = file + ".antes-de-progression";
		if (!File.Exists(old)) File.Copy(file, old);
		File.WriteAllText(file, Json.Serialize(all), Plain);
	}

	/** An instance as Prism makes them itself; the mod in it is the same file on the disk, not a second one. */
	void Instance(string root, string list) {
		string at = Path.Combine(list, Name), mods = Path.Combine(at, "minecraft", "mods");
		if (Directory.Exists(Path.Combine(at, ".minecraft"))) mods = Path.Combine(at, ".minecraft", "mods");
		Write(Path.Combine(at, "mmc-pack.json"), "{\"components\":[{\"important\":true,\"uid\":\"net.minecraft\",\"version\":\"" + Minecraft + "\"},{\"uid\":\"net.fabricmc.fabric-loader\",\"version\":\"" + Loader + "\"}],\"formatVersion\":1}");
		if (!File.Exists(Path.Combine(at, "instance.cfg")))
			Write(Path.Combine(at, "instance.cfg"), "[General]\nConfigVersion=1.2\nInstanceType=OneSix\nname=" + Name + "\niconKey=" + Id + "\nOverrideMemory=true\nMinMemAlloc=1024\nMaxMemAlloc=4096\n");
		Directory.CreateDirectory(Path.Combine(root, "icons"));
		File.WriteAllBytes(Path.Combine(root, "icons", Id + ".png"), Bytes("icon.png"));
		Directory.CreateDirectory(mods);
		Old(mods);
		string to = Path.Combine(mods, Path.GetFileName(Jar));
		if (!File.Exists(to) && !Link(to, Jar)) File.Copy(Jar, to);
		Options(Path.GetDirectoryName(mods));
	}

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateHardLink(string link, string file, IntPtr none);
	static bool Link(string link, string file) { try { return CreateHardLink(link, file, IntPtr.Zero); } catch (Exception) { return false; } }

	/** For every other launcher: the open modpack file most of them can import. The mod itself stays on GitHub, its address is in it. */
	public void MakePack() {
		string sha1, sha512;
		using (var one = SHA1.Create()) using (var five = SHA512.Create()) using (var file = File.OpenRead(Jar)) {
			var buffer = new byte[1 << 20]; int n;
			while ((n = file.Read(buffer, 0, buffer.Length)) > 0) { one.TransformBlock(buffer, 0, n, null, 0); five.TransformBlock(buffer, 0, n, null, 0); }
			one.TransformFinalBlock(buffer, 0, 0); five.TransformFinalBlock(buffer, 0, 0); sha1 = Hex(one.Hash); sha512 = Hex(five.Hash);
		}
		string jar = Path.GetFileName(Jar);
		var index = new Dictionary<string, object> { { "formatVersion", 1 }, { "game", "minecraft" }, { "versionId", Regex.Match(jar, @"[0-9.]+[0-9]").Value }, { "name", Name },
			{ "files", new object[] { new Dictionary<string, object> { { "path", "mods/" + jar }, { "hashes", new Dictionary<string, object> { { "sha1", sha1 }, { "sha512", sha512 } } },
				{ "env", new Dictionary<string, object> { { "client", "required" }, { "server", "optional" } } }, { "downloads", new[] { url } }, { "fileSize", size } } } },
			{ "dependencies", new Dictionary<string, object> { { "minecraft", Minecraft }, { "fabric-loader", Loader } } } };
		string to = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name + ".mrpack");
		using (var stream = File.Create(to)) using (var zip = new ZipArchive(stream, ZipArchiveMode.Create)) {
			using (var w = new StreamWriter(zip.CreateEntry("modrinth.index.json").Open(), Plain)) w.Write(Json.Serialize(index));
			using (var w = new StreamWriter(zip.CreateEntry("overrides/options.txt").Open(), Plain)) w.Write(FirstOptions());
		}
		Pack = to;
	}

	static string FirstOptions() {
		string text = "version:4790\nonboardAccessibility:false\n";
		if (Text.Es) {
			string place = CultureInfo.CurrentUICulture.Name.ToLowerInvariant().Replace('-', '_');
			text += "lang:" + (new[] { "es_ar", "es_cl", "es_ec", "es_es", "es_mx", "es_uy", "es_ve" }.Contains(place) ? place : "es_mx") + "\n";
		}
		return text;
	}

	/** The first start: straight to our own title screen, in the language of this computer. */
	static void Options(string game) { string file = Path.Combine(game, "options.txt"); if (!File.Exists(file)) Write(file, FirstOptions()); }

	/** An older version beside the new one would stop the game. */
	void Old(string mods) {
		foreach (string file in Directory.GetFiles(mods, "progression-reimagined-*.jar"))
			if (Path.GetFileName(file) != Path.GetFileName(Jar)) {
				try { File.Delete(file); } catch (Exception) { throw new Problem(Text.T("El juego está abierto. Ciérralo y pulsa otra vez.", "The game is open. Close it and press again.")); }
			}
	}

	// ---- the mod ----
	public void Run(Action<string, double> say) {
		ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
		say(Text.T("Buscando la última versión…", "Looking for the latest version…"), -1);
		string mods = Path.Combine(Folder, "mods");
		Directory.CreateDirectory(mods);
		Stage = 0;
		Ask();
		Jar = Path.Combine(mods, Jar);
		if (!Good(Jar, say)) { Stage = 1; Fetch(say); }
		Old(mods);
		Options(Folder);
		Stage = 3;
		say(Text.T("Añadiendo la versión…", "Adding the version…"), -1);
		var wanted = Launchers.Where(l => l.Wanted).ToList();
		Former();
		var bad = new List<string>();
		foreach (var launcher in wanted) try { launcher.Put(); } catch (Problem) { throw; } catch (Exception e) { bad.Add(launcher.Name + ": " + e.Message); }
		if (wanted.Count == 0) { Version(Game, Name, "official.json"); MakePack(); }
		if (bad.Count > 0 && bad.Count == wanted.Count) throw new Problem(string.Join("\n", bad));
		Stage = 4;
	}

	static HttpWebRequest Request(string to) {
		var request = (HttpWebRequest) WebRequest.Create(to);
		request.UserAgent = "progression-reimagined-installer"; request.Timeout = request.ReadWriteTimeout = 30000;
		return request;
	}

	public void Ask() {
		string api = "https://api.github.com/repos/" + Repo + "/releases/latest";
#if TEST
		api = Environment.GetEnvironmentVariable("SETUP_API") ?? api;
#endif
		try {
			string text;
			using (var answer = Request(api).GetResponse()) using (var reader = new StreamReader(answer.GetResponseStream(), Encoding.UTF8)) text = reader.ReadToEnd();
			foreach (Dictionary<string, object> asset in (System.Collections.IEnumerable) Json.Deserialize<Dictionary<string, object>>(text)["assets"]) {
				if (!Regex.IsMatch((string) asset["name"], @"^progression-reimagined-[0-9.]+\.jar$")) continue;
				Jar = (string) asset["name"]; url = (string) asset["browser_download_url"]; size = Convert.ToInt64(asset["size"]);
				object digest; sha256 = asset.TryGetValue("digest", out digest) && digest != null ? ((string) digest).Replace("sha256:", "") : "";
				return;
			}
		} catch (Exception) { }
		throw new Problem(Text.T("No hay respuesta de GitHub. Mira tu conexión a internet y prueba otra vez en unos minutos.", "GitHub does not answer. Check your internet connection and try again in a few minutes."));
	}

	static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }

	bool Good(string file, Action<string, double> say) {
		if (!File.Exists(file) || new FileInfo(file).Length != size) return false;
		if (sha256 == "") return true;
		say(Text.T("Comprobando el archivo…", "Checking the file…"), -1);
		using (var hash = SHA256.Create()) using (var stream = File.OpenRead(file)) return Hex(hash.ComputeHash(stream)) == sha256;
	}

	void Fetch(Action<string, double> say) {
		string part = Jar + ".part";
		try { if (new DriveInfo(Path.GetPathRoot(part)).AvailableFreeSpace < 4L << 30) throw new Problem(Text.T("Hacen falta 4 GB libres en el disco. Libera espacio y prueba otra vez.", "You need 4 GB free on the disk. Make room and try again.")); } catch (ArgumentException) { } catch (IOException) { }
		int misses = 0;
		while (true) {
			long there = File.Exists(part) ? new FileInfo(part).Length : 0;
			if (there > size) { File.Delete(part); there = 0; }
			if (there == size) {
				Stage = 2;
				if (Good(part, say)) break;
				Stage = 1;
				File.Delete(part); there = 0; misses++;
			}
			try {
				var request = Request(url);
				if (there > 0) request.AddRange(there);
				using (var answer = (HttpWebResponse) request.GetResponse()) using (var from = answer.GetResponseStream())
				using (var to = new FileStream(part, answer.StatusCode == HttpStatusCode.PartialContent ? FileMode.Append : FileMode.Create)) {
					if (answer.StatusCode != HttpStatusCode.PartialContent) there = 0;
					var buffer = new byte[1 << 17]; int n; var clock = Stopwatch.StartNew(); long begun = there, shown = -1000;
					while ((n = from.Read(buffer, 0, buffer.Length)) > 0) {
						to.Write(buffer, 0, n); there += n;
						if (clock.ElapsedMilliseconds - shown < 150) continue;
						shown = clock.ElapsedMilliseconds;
						double speed = (there - begun) / Math.Max(0.5, clock.Elapsed.TotalSeconds); int left = (int) ((size - there) / Math.Max(1, speed));
						say(string.Format(Text.T("{0:N0} de {1:N0} MB", "{0:N0} of {1:N0} MB"), there / 1048576.0, size / 1048576.0)
							+ (clock.ElapsedMilliseconds < 3000 ? "" : "  ·  " + (left < 90 ? Text.T("falta menos de 2 minutos", "less than 2 minutes left") : string.Format(Text.T("faltan unos {0} minutos", "about {0} minutes left"), (left + 30) / 60))), there / (double) size);
						misses = 0;
					}
				}
			} catch (WebException) { misses++; } catch (IOException) { misses++; }
			if (misses > 6) throw new Problem(Text.T("La descarga se corta. Prueba otra vez: sigue donde estaba.", "The download keeps stopping. Try again: it goes on where it was."));
			if (misses > 0) Thread.Sleep(2000);
		}
		if (File.Exists(Jar)) File.Delete(Jar);
		File.Move(part, Jar);
	}

	public static Stream Inside(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }
	static byte[] Bytes(string name) { using (var s = Inside(name)) using (var m = new MemoryStream()) { s.CopyTo(m); return m.ToArray(); } }
}

/** Drawn after the installers of Windows 11: white, its font and its blue, two ordinary buttons at the bottom right. */
class Window : Form {
	enum Page { Start, Busy, Done, Failed }
	const int W = 660, H = 540, Banner = 132, Foot = 64, Side = 32;
	static readonly Color Ink = Color.FromArgb(27, 27, 27), Grey = Color.FromArgb(96, 96, 96), Edge = Color.FromArgb(229, 229, 229), Blue = Color.FromArgb(0, 103, 192), Green = Color.FromArgb(15, 123, 15), Red = Color.FromArgb(196, 43, 28);
	readonly Work work = new Work();
	readonly Image back = Image.FromStream(Work.Inside("back.jpg")), logo = Image.FromStream(Work.Inside("logo.png"));
	readonly float scale; readonly string face;
	readonly List<KeyValuePair<RectangleF, Action>> spots = new List<KeyValuePair<RectangleF, Action>>();
	readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 33 };
	Page page = Page.Start; string line = ""; double part = -1; PointF mouse = new PointF(-1, -1); bool held; int turn; bool asked;

	public Window() {
		using (var g = CreateGraphics()) scale = Math.Max(1f, g.DpiX / 96f);
		var fonts = new InstalledFontCollection().Families.Select(f => f.Name).ToList();
		face = new[] { "Segoe UI Variable Text", "Segoe UI", "Open Sans" }.FirstOrDefault(fonts.Contains) ?? "Arial";
		Text = T("Instalar ", "Install ") + Work.Name; Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? Icon;
		AutoScaleMode = AutoScaleMode.None; FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
		ClientSize = new Size((int) (W * scale), (int) (H * scale)); DoubleBuffered = true; BackColor = Color.White;
		clock.Tick += (s, e) => { turn++; Invalidate(); };
		Shown += (s, e) => new Thread(() => { try { work.Ask(); } catch (Exception) { } asked = true; Later(Invalidate); }) { IsBackground = true }.Start();
		FormClosing += (s, e) => {
			if (page == Page.Busy && MessageBox.Show(this, T("La instalación no ha terminado. ¿Quieres salir? La próxima vez sigue donde estaba.", "The installation has not finished. Do you want to leave? Next time it goes on where it was."), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.No) e.Cancel = true;
		};
	}

	static string T(string spanish, string english) { return global::Text.T(spanish, english); }
	void Later(Action what) { try { BeginInvoke(what); } catch (InvalidOperationException) { } }

	protected override void OnMouseMove(MouseEventArgs e) { mouse = new PointF(e.X / scale, e.Y / scale); Cursor = spots.Any(s => s.Key.Contains(mouse)) ? Cursors.Hand : Cursors.Default; Invalidate(); }
	protected override void OnMouseLeave(EventArgs e) { mouse = new PointF(-1, -1); held = false; Invalidate(); }
	protected override void OnMouseDown(MouseEventArgs e) { held = true; Invalidate(); }
	protected override void OnMouseUp(MouseEventArgs e) { held = false; var hit = spots.LastOrDefault(s => s.Key.Contains(mouse)); if (hit.Value != null) hit.Value(); Invalidate(); }
	protected override bool ProcessDialogKey(Keys key) {
		if (key == Keys.Escape) { Close(); return true; }
		if (key == Keys.Enter && page != Page.Busy) { if (page == Page.Done) Close(); else Install(); return true; }
		return base.ProcessDialogKey(key);
	}

	public void Install() {
		if (page == Page.Busy) return;
		page = Page.Busy; line = ""; part = -1; clock.Start(); Invalidate();
		new Thread(() => {
			Page end = Page.Done; string said = "";
			try { work.Run((text, p) => { line = text; part = p; }); } catch (Exception e) { end = Page.Failed; said = e.Message; }
			Later(() => { page = end; line = said; clock.Stop(); Invalidate(); });
		}) { IsBackground = true }.Start();
	}

	static void Open(string what) { try { Process.Start(what); } catch (Exception) { } }

	// ---- drawing ----
	float Say(Graphics g, string text, float size, Color color, float x, float y, float w = 596, FontStyle style = FontStyle.Regular, StringAlignment to = StringAlignment.Near) {
		using (var font = new Font(face, size, style, GraphicsUnit.Pixel)) using (var brush = new SolidBrush(color)) using (var form = new StringFormat(StringFormat.GenericTypographic) { Alignment = to, Trimming = StringTrimming.EllipsisPath }) {
			var box = g.MeasureString(text, font, (int) w, form); g.DrawString(text, font, brush, new RectangleF(x, y, w, box.Height + 2), form); return box.Height;
		}
	}

	static GraphicsPath Round(RectangleF r, float c) {
		var p = new GraphicsPath(); p.AddArc(r.X, r.Y, c, c, 180, 90); p.AddArc(r.Right - c, r.Y, c, c, 270, 90); p.AddArc(r.Right - c, r.Bottom - c, c, c, 0, 90); p.AddArc(r.X, r.Bottom - c, c, c, 90, 90); p.CloseFigure(); return p;
	}

	void Fill(Graphics g, RectangleF r, float c, Color color, Color? edge = null) {
		using (var path = Round(r, c)) { using (var b = new SolidBrush(color)) g.FillPath(b, path); if (edge != null) using (var pen = new Pen(edge.Value)) g.DrawPath(pen, path); }
	}

	void Tick(Graphics g, float x, float y, float s, Color color, float w) {
		using (var pen = new Pen(color, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawLines(pen, new[] { new PointF(x, y + s * 0.5f), new PointF(x + s * 0.36f, y + s * 0.86f), new PointF(x + s, y + s * 0.14f) });
	}

	void Push(Graphics g, string text, float right, bool main, Action what) {
		var r = new RectangleF(right - 116, H - 48, 116, 32); bool over = r.Contains(mouse);
		if (main) Fill(g, r, 8, over ? held ? Color.FromArgb(51, 133, 205) : Color.FromArgb(25, 117, 197) : Blue);
		else Fill(g, r, 8, over ? Color.FromArgb(246, 246, 246) : Color.FromArgb(253, 253, 253), Color.FromArgb(208, 208, 208));
		Say(g, text, 14, main ? Color.White : Ink, r.X, r.Y + 7, r.Width, FontStyle.Regular, StringAlignment.Center);
		spots.Add(new KeyValuePair<RectangleF, Action>(r, what));
	}

	void Go(Graphics g, string text, float x, float y, float w, Action what) {
		var r = new RectangleF(x, y - 3, w, 24);
		Say(g, text, 13, Blue, x, y, w, r.Contains(mouse) ? FontStyle.Underline : FontStyle.Regular); spots.Add(new KeyValuePair<RectangleF, Action>(r, what));
	}

	protected override void OnPaint(PaintEventArgs e) {
		var g = e.Graphics; spots.Clear();
		g.ScaleTransform(scale, scale); g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
		g.DrawImage(back, new RectangleF(0, 0, W, Banner));
		using (var shade = new LinearGradientBrush(new RectangleF(-1, 0, W + 2, Banner), Color.FromArgb(150, 16, 22, 34), Color.FromArgb(0, 16, 22, 34), 0f)) g.FillRectangle(shade, 0, 0, W, Banner);
		g.DrawImage(logo, new RectangleF(Side, 34, 276, 64));
		using (var b = new SolidBrush(Color.FromArgb(243, 243, 243))) g.FillRectangle(b, 0, H - Foot, W, Foot);
		using (var pen = new Pen(Edge)) g.DrawLine(pen, 0, H - Foot, W, H - Foot);
		float y = Banner + 26;
		if (page == Page.Start) Start(g, y); else if (page == Page.Busy) Busy(g, y); else if (page == Page.Done) Done(g, y); else Failed(g, y);
		Go(g, T("Página del proyecto en GitHub", "Project page on GitHub"), Side, H - 41, 210, () => Open(Work.Site));
	}

	void Start(Graphics g, float y) {
		Say(g, T("Instalar ", "Install ") + Work.Name, 20, Ink, Side, y, 596, FontStyle.Bold); y += 42;
		string none = asked ? T("Se consulta al instalar", "Looked up while installing") : T("Consultando…", "Looking it up…");
		var facts = new[] { T("Versión", "Version"), work.Newest ?? none, T("Descarga", "Download"), work.Size > 0 ? string.Format(T("{0:N0} MB, desde GitHub", "{0:N0} MB, from GitHub"), work.Size / 1048576.0) : none,
			T("Requiere", "Uses"), T("Minecraft 26.1.2 con Fabric 0.20.1 (lo prepara el instalador)", "Minecraft 26.1.2 with Fabric 0.20.1 (set up by this installer)"), T("Carpeta", "Folder"), work.Folder };
		for (int i = 0; i < facts.Length; i += 2) { Say(g, facts[i], 13, Grey, Side, y, 100); Say(g, facts[i + 1], 13, Ink, Side + 104, y, 490); y += 25; }
		y += 15;
		if (work.Launchers.Count == 0) { Say(g, T("No se ha encontrado ningún launcher de Minecraft. Puedes instalar igualmente y añadirlo después.", "No Minecraft launcher was found. You can install anyway and add one later."), 13, Red, Side, y); }
		else {
			Say(g, T("Añadir la versión a:", "Add the version to:"), 13, Grey, Side, y); y += 25;
			foreach (var l in work.Launchers.Take(5)) {
				var box = new RectangleF(Side, y, 18, 18); var row = new RectangleF(Side, y - 2, 420, 23); var one = l;
				if (l.Wanted) { Fill(g, box, 6, Blue); Tick(g, box.X + 4.5f, box.Y + 4.5f, 9, Color.White, 1.6f); } else Fill(g, box, 6, row.Contains(mouse) ? Color.FromArgb(243, 243, 243) : Color.White, Color.FromArgb(138, 138, 138));
				Say(g, l.Name, 13, Ink, Side + 28, y, 420); spots.Add(new KeyValuePair<RectangleF, Action>(row, () => one.Wanted = !one.Wanted)); y += 25;
			}
		}
		Push(g, T("Cancelar", "Cancel"), W - 24, false, Close); Push(g, T("Instalar", "Install"), W - 24 - 124, true, Install);
	}

	void Busy(Graphics g, float y) {
		Say(g, T("Instalando ", "Installing ") + Work.Name, 20, Ink, Side, y, 596, FontStyle.Bold); y += 48;
		var steps = new[] { T("Buscar la última versión", "Find the latest version"), T("Descargar el mod desde GitHub", "Download the mod from GitHub"), T("Comprobar que el archivo es el original", "Check that the file is the original"), T("Añadir la versión a tus launchers", "Add the version to your launchers") };
		for (int i = 0; i < steps.Length; i++) {
			if (i < work.Stage) { g.FillEllipse(new SolidBrush(Green), Side, y, 18, 18); Tick(g, Side + 5, y + 5, 8, Color.White, 1.6f); }
			else if (i == work.Stage) { using (var pen = new Pen(Color.FromArgb(214, 214, 214), 2.4f)) g.DrawEllipse(pen, Side + 1.5f, y + 1.5f, 15, 15); using (var pen = new Pen(Blue, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, Side + 1.5f, y + 1.5f, 15, 15, turn * 11 % 360, 100); }
			else using (var pen = new Pen(Color.FromArgb(200, 200, 200), 1.4f)) g.DrawEllipse(pen, Side + 1.5f, y + 1.5f, 15, 15);
			Say(g, steps[i], 14, i > work.Stage ? Color.FromArgb(150, 150, 150) : Ink, Side + 30, y - 1, 420);
			if (i == 1 && work.Stage == 1) Say(g, part < 0 ? "" : string.Format("{0:N0} %", Math.Floor(part * 100)), 14, Ink, W - Side - 100, y - 1, 100, FontStyle.Regular, StringAlignment.Far);
			y += 31;
			if (i == 1 && work.Stage == 1) {
				var bar = new RectangleF(Side + 30, y - 1, W - 2 * Side - 30, 4);
				Fill(g, bar, 4, Color.FromArgb(225, 225, 225)); if (part >= 0) Fill(g, new RectangleF(bar.X, bar.Y, Math.Max(4, bar.Width * (float) part), 4), 4, Blue);
				Say(g, part < 0 ? "" : line, 12, Grey, Side + 30, y + 10, 500); y += 38;
			}
		}
		Push(g, T("Cancelar", "Cancel"), W - 24, false, Close);
	}

	void Done(Graphics g, float y) {
		g.FillEllipse(new SolidBrush(Green), Side, y + 1, 26, 26); Tick(g, Side + 7, y + 8, 12, Color.White, 2.2f);
		Say(g, T("Instalación completada", "Installation complete"), 20, Ink, Side + 38, y, 540, FontStyle.Bold); y += 46;
		var rows = new List<string> { T("Cierra tu launcher si está abierto y vuelve a abrirlo.", "Close your launcher if it is open, and open it again.") };
		var used = work.Launchers.Where(l => l.Wanted).ToList();
		foreach (var same in used.GroupBy(l => l.Step)) rows.Add((used.Count == 1 ? T("En él, ", "In it, ") : string.Join(", ", same.Select(l => l.Name)) + ": ") + same.Key + ".");
		if (used.Count == 0) rows.Add(T("Elige la versión «Progression Reimagined», o importa el archivo .mrpack de tu escritorio.", "Pick the version “Progression Reimagined”, or import the .mrpack file on your desktop."));
		rows.Add(T("Inicia el juego y pulsa Jugar. La primera vez tarda un poco más.", "Start the game and press Play. The first time takes a little longer."));
		for (int i = 0; i < rows.Count; i++) { Say(g, (i + 1) + ".", 14, Grey, Side, y, 20); y += Math.Max(19, Say(g, rows[i], 14, Ink, Side + 24, y, 566)) + 9; }
		y += 6; Say(g, T("El juego se actualiza solo. Este instalador ya no hace falta.", "The game updates by itself. You do not need this installer any more."), 13, Grey, Side, y); y += 32;
		if (work.Pack == null) Go(g, T("Uso otro launcher: crear un archivo .mrpack para importarlo", "I use another launcher: make an .mrpack file to import"), Side, y, 420, () => { try { work.MakePack(); } catch (Exception x) { MessageBox.Show(this, x.Message, Text); } });
		else Say(g, T("El archivo «Progression Reimagined.mrpack» está en tu escritorio.", "The file “Progression Reimagined.mrpack” is on your desktop."), 13, Green, Side, y);
		Push(g, T("Finalizar", "Finish"), W - 24, true, Close);
	}

	void Failed(Graphics g, float y) {
		Say(g, T("No se ha podido completar la instalación", "The installation could not be completed"), 20, Ink, Side, y, 596, FontStyle.Bold); y += 44;
		y += Say(g, line, 14, Ink, Side, y) + 14;
		if (work.Stage < 3) Say(g, T("No se ha cambiado nada en tus launchers. Lo descargado se conserva.", "Nothing was changed in your launchers. What was downloaded is kept."), 13, Grey, Side, y);
		Push(g, T("Cerrar", "Close"), W - 24, false, Close); Push(g, T("Reintentar", "Try again"), W - 24 - 124, true, Install);
	}

	[STAThread] static void Main(string[] args) {
		if (args.Contains("/silent")) { try { new Work().Run((t, p) => { }); Console.WriteLine("ok"); } catch (Exception e) { Console.WriteLine("failed: " + e.Message); Environment.ExitCode = 1; } return; }
		Application.EnableVisualStyles();
		var window = new Window();
#if TEST
		if (args.Contains("/press")) window.Shown += (s, e) => window.Install();
#endif
		Application.Run(window);
	}
}
