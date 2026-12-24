using JustGitNet.Data;

namespace JustGitNet.Learning;

/// <summary>What the pages say about a station. Example is what to type, or null when it happens on the site.</summary>
public sealed record StationInfo(Station Station, string Name, string Text, string? Example = null)
{
    public static readonly IReadOnlyList<StationInfo> All =
    [
        new(Station.Token, "Token",
            "Git şifrenizi değil, bir erişim token'ı ister. Hesabım sayfasından oluşturun. Kaybolursa yalnızca onu iptal edersiniz."),
        new(Station.Clone, "Clone",
            "Clone, repoyu bütün geçmişiyle bilgisayarınıza indirir. Artık internet olmadan da çalışabilirsiniz.",
            "git clone <repo adresi>"),
        new(Station.Push, "Push",
            "Commit değişikliği kendi bilgisayarınızda kaydeder. Push, commit'lerinizi sunucuya gönderir.",
            "git add .\ngit commit -m \"Ne yaptığınız\"\ngit push"),
        new(Station.Branch, "Branch",
            "Branch, ana hattan ayrılan bir yan hattır. Yeni bir işi orada denersiniz; main etkilenmez.",
            "git switch -c yeni-is\ngit push -u origin yeni-is"),
        new(Station.Commit, "Commit inceleme",
            "Commit listesinde bir mesaja tıklayın. Yeşil satırlar eklenen, kırmızılar silinen satırlardır."),
        new(Station.Preview, "Merge önizleme",
            "Branch listesindeki \"Merge önizle\", hiçbir şeyi değiştirmeden sonucu ve conflict'leri gösterir."),
        new(Station.Merge, "Merge",
            "Merge, yan hattı ana hatta bağlar. --no-ff, bağlandığı yeri geçmişte bir aktarma durağı olarak bırakır.",
            "git switch main\ngit pull\ngit merge --no-ff yeni-is\ngit push"),
        new(Station.Tag, "Etiket",
            "Etiket (tag) tek bir commit'e verilen kalıcı addır. Genellikle sürümleri işaretler.",
            "git tag v1.0\ngit push origin v1.0"),
    ];

    public static StationInfo Of(Station station) => All.Single(info => info.Station == station);

    public static string RankOf(int reached) => reached switch
    {
        < 3 => "Yolcu",
        < 6 => "Makasçı",
        < 8 => "Makinist",
        _ => "Hat şefi",
    };
}

/// <summary>A user's line as it is drawn. The new stations are among those reached.</summary>
public sealed record LineView(IReadOnlySet<Station> Reached, IReadOnlyList<Station> New);
