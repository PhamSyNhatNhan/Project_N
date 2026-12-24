using System;
using Newtonsoft.Json.Linq;

// Machine preferences, independent of profile/world/gameplay content.
public sealed class PNUserSettings
{
    public const int SchemaVersion = 10, MaxBytes = 16384;
    public static bool ValidFrameRate(int value) => value == 0 || value == 30 || value == 60 || value == 90 || value == 120 || value == 144;
    public string Locale { get; private set; }
    public int TargetFrameRate { get; private set; }
    public string MobileIconSet { get; private set; }
    public string MobilePalette { get; private set; }
    // How the player's character picks its target automatically (schema 3; older files read as Nearest).
    public PNTargetMode AutoTargetMode { get; private set; }
    public bool ShowPcControls { get; private set; }
    public bool ShowPcBindingLabels { get; private set; }
    // The overlap shadow between the parts of a puppet (schema 6; older files read as Actors).
    public PNPaperShadowMode PaperShadow { get; private set; }
    // How the ink marks are made: baked into the pages or live (schema 7; older files read as Baked).
    public PNInkMode InkMode { get; private set; }
    // Schema 8 (older files read as: this device's level, the window as the system opened it).
    public PNGroundDetail GroundDetail { get; private set; }
    public PNWindowMode WindowMode { get; private set; }
    public int ScreenWidth { get; private set; }
    public int ScreenHeight { get; private set; }
    // A finger on the scene uses what is held in the sandbox (schema 9; older files read as on). Off, it only chooses the place.
    public bool TouchScene { get; private set; } = true;
    // Schema 10 (older files read as: this machine's own memory for pictures, the scene drawn at the full screen).
    public PNPictureMemory PictureMemory { get; private set; }
    public int RenderScale { get; private set; }
    public PNUserSettings(string locale = null, int targetFrameRate = 60)
        :this(locale,targetFrameRate,PNMobileStyleDefaults.IconSet,PNMobileStyleDefaults.Palette) { }
    public PNUserSettings(string locale,int targetFrameRate,string mobileIconSet,string mobilePalette,PNTargetMode autoTargetMode=PNTargetMode.Nearest)
        :this(locale,targetFrameRate,mobileIconSet,mobilePalette,autoTargetMode,false) { }
    public PNUserSettings(string locale,int targetFrameRate,string mobileIconSet,string mobilePalette,PNTargetMode autoTargetMode,bool showPcControls,bool showPcBindingLabels=true,PNPaperShadowMode paperShadow=PNPaperShadowMode.Actors,PNInkMode inkMode=PNInkMode.Baked)
    {
        Locale = locale == null ? null : PNLocalizationCatalog.Code(locale);
        if (!ValidFrameRate(targetFrameRate)) throw new ArgumentOutOfRangeException(nameof(targetFrameRate));
        if (!Enum.IsDefined(typeof(PNTargetMode), autoTargetMode)) throw new ArgumentOutOfRangeException(nameof(autoTargetMode));
        if (!Enum.IsDefined(typeof(PNPaperShadowMode), paperShadow)) throw new ArgumentOutOfRangeException(nameof(paperShadow));
        if (!Enum.IsDefined(typeof(PNInkMode), inkMode)) throw new ArgumentOutOfRangeException(nameof(inkMode));
        TargetFrameRate = targetFrameRate;
        MobileIconSet=EveEngine.EveId.Parse(mobileIconSet).ToString();MobilePalette=EveEngine.EveId.Parse(mobilePalette).ToString();
        AutoTargetMode=autoTargetMode;
        ShowPcControls=showPcControls;
        ShowPcBindingLabels=showPcBindingLabels;
        PaperShadow=paperShadow;
        InkMode=inkMode;
    }
    // A copy with one choice changed: every other field is carried over.
    private PNUserSettings With(Action<PNUserSettings> change) { var copy = (PNUserSettings)MemberwiseClone(); change(copy); return copy; }
    private static T Known<T>(T value) where T : struct => Enum.IsDefined(typeof(T), value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    public PNUserSettings WithLocale(string value) => With(c => c.Locale = value == null ? null : PNLocalizationCatalog.Code(value));
    public PNUserSettings WithFrameRate(int value) => With(c => c.TargetFrameRate = ValidFrameRate(value) ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    public PNUserSettings WithMobileStyle(string iconSet, string palette) => With(c => { c.MobileIconSet = EveEngine.EveId.Parse(iconSet).ToString(); c.MobilePalette = EveEngine.EveId.Parse(palette).ToString(); });
    public PNUserSettings WithAutoTargetMode(PNTargetMode value) => With(c => c.AutoTargetMode = Known(value));
    public PNUserSettings WithShowPcControls(bool value) => With(c => c.ShowPcControls = value);
    public PNUserSettings WithShowPcBindingLabels(bool value) => With(c => c.ShowPcBindingLabels = value);
    public PNUserSettings WithPaperShadow(PNPaperShadowMode value) => With(c => c.PaperShadow = Known(value));
    public PNUserSettings WithInkMode(PNInkMode value) => With(c => c.InkMode = Known(value));
    public PNUserSettings WithGroundDetail(PNGroundDetail value) => With(c => c.GroundDetail = Known(value));
    public PNUserSettings WithWindowMode(PNWindowMode value) => With(c => c.WindowMode = Known(value));
    public PNUserSettings WithTouchScene(bool value) => With(c => c.TouchScene = value);
    public PNUserSettings WithPictureMemory(PNPictureMemory value) => With(c => c.PictureMemory = Known(value));
    public PNUserSettings WithRenderScale(int percent) => With(c => c.RenderScale = PNRenderScales.Valid(percent) ? percent : throw new ArgumentOutOfRangeException(nameof(percent)));
    public PNUserSettings WithScreenSize(int width, int height) => With(c =>
    {
        if (!PNScreenSizes.Valid(width, height)) throw new ArgumentOutOfRangeException(nameof(width));
        c.ScreenWidth = width; c.ScreenHeight = height;
    });
    // Comparison helper for a draft: the saved text, or the empty string while the locale is still unresolved.
    public string ToJsonOrNull() => Locale == null ? "" : ToJson();
    public string ToJson()
    {
        if (Locale == null) throw new InvalidOperationException("Default locale must be resolved before saving.");
        return new JObject(new JProperty("schemaVersion", SchemaVersion), new JProperty("locale", Locale), new JProperty("targetFrameRate", TargetFrameRate),new JProperty("mobileIconSet",MobileIconSet),new JProperty("mobilePalette",MobilePalette),new JProperty("autoTargetMode",PNTargetRule.ModeId(AutoTargetMode)),new JProperty("showPcControls",ShowPcControls),new JProperty("showPcBindingLabels",ShowPcBindingLabels),new JProperty("paperShadow",PNPaperShadowModes.Id(PaperShadow)),new JProperty("inkMode",PNInkModes.Id(InkMode)),new JProperty("groundDetail",PNGroundDetails.Id(GroundDetail)),new JProperty("windowMode",PNWindowModes.Id(WindowMode)),new JProperty("resolution",PNScreenSizes.Id(ScreenWidth,ScreenHeight)),new JProperty("touchScene",TouchScene),new JProperty("pictureMemory",PNPictureMemories.Id(PictureMemory)),new JProperty("renderScale",PNRenderScales.Id(RenderScale))).ToString();
    }
    public static PNUserSettings Parse(string json, out bool unsupported)
    {
        unsupported = false;
        var root = PNLocalizationCatalog.Object(json, MaxBytes, "settings.json");
        if (root["schemaVersion"]?.Type != JTokenType.Integer) throw new FormatException("Invalid settings schema.");
        var version = (long)root["schemaVersion"];
        if (version > SchemaVersion) { unsupported = true; return null; }
        if (version < 1) throw new FormatException("Invalid settings schema.");
        foreach (var field in root.Properties())
            if (field.Name != "schemaVersion" && field.Name != "locale" && field.Name != "targetFrameRate" && !(version>=2&&(field.Name=="mobileIconSet"||field.Name=="mobilePalette")) && !(version>=3&&field.Name=="autoTargetMode") && !(version>=4&&field.Name=="showPcControls") && !(version>=5&&field.Name=="showPcBindingLabels") && !(version>=6&&field.Name=="paperShadow") && !(version>=7&&field.Name=="inkMode") && !(version>=8&&(field.Name=="groundDetail"||field.Name=="windowMode"||field.Name=="resolution")) && !(version>=9&&field.Name=="touchScene") && !(version>=10&&(field.Name=="pictureMemory"||field.Name=="renderScale"))) { unsupported = true; return null; }
        if (root["locale"]?.Type != JTokenType.String || root["targetFrameRate"]?.Type != JTokenType.Integer) throw new FormatException("Invalid settings fields.");
        long fps = (long)root["targetFrameRate"];
        if (fps < 0 || fps > int.MaxValue || !ValidFrameRate((int)fps)) throw new FormatException("Unsupported frame rate.");
        if(version==1)return new PNUserSettings((string)root["locale"], (int)fps);
        if(root["mobileIconSet"]?.Type!=JTokenType.String||root["mobilePalette"]?.Type!=JTokenType.String)throw new FormatException("Invalid mobile style IDs.");
        if(version==2)return new PNUserSettings((string)root["locale"], (int)fps,(string)root["mobileIconSet"],(string)root["mobilePalette"]);
        if(root["autoTargetMode"]?.Type!=JTokenType.String)throw new FormatException("Invalid auto target mode.");
        if(version>=4&&root["showPcControls"]?.Type!=JTokenType.Boolean)throw new FormatException("Invalid PC controls preference.");
        if(version>=5&&root["showPcBindingLabels"]?.Type!=JTokenType.Boolean)throw new FormatException("Invalid PC binding labels preference.");
        if(version>=6&&root["paperShadow"]?.Type!=JTokenType.String)throw new FormatException("Invalid paper shadow preference.");
        if(version>=7&&root["inkMode"]?.Type!=JTokenType.String)throw new FormatException("Invalid ink mode preference.");
        if(version>=8&&(root["groundDetail"]?.Type!=JTokenType.String||root["windowMode"]?.Type!=JTokenType.String||root["resolution"]?.Type!=JTokenType.String))throw new FormatException("Invalid ground detail or display preference.");
        if(version>=9&&root["touchScene"]?.Type!=JTokenType.Boolean)throw new FormatException("Invalid touch preference.");
        if(version>=10&&(root["pictureMemory"]?.Type!=JTokenType.String||root["renderScale"]?.Type!=JTokenType.String))throw new FormatException("Invalid picture memory or render scale.");
        var read = new PNUserSettings((string)root["locale"], (int)fps,(string)root["mobileIconSet"],(string)root["mobilePalette"],PNTargetRule.ParseMode((string)root["autoTargetMode"]),version>=4&&(bool)root["showPcControls"],version<5||(bool)root["showPcBindingLabels"],version<6?PNPaperShadowMode.Actors:PNPaperShadowModes.Parse((string)root["paperShadow"]),version<7?PNInkMode.Baked:PNInkModes.Parse((string)root["inkMode"]));
        if (version < 8) return read;
        PNScreenSizes.Parse((string)root["resolution"], out int width, out int height);
        read = read.WithGroundDetail(PNGroundDetails.Parse((string)root["groundDetail"])).WithWindowMode(PNWindowModes.Parse((string)root["windowMode"])).WithScreenSize(width, height).WithTouchScene(version < 9 || (bool)root["touchScene"]);
        return version < 10 ? read : read.WithPictureMemory(PNPictureMemories.Parse((string)root["pictureMemory"])).WithRenderScale(PNRenderScales.Parse((string)root["renderScale"]));
    }
}
