using JustGitNet.Data;

namespace JustGitNet.Learning;

/// <summary>What the pages say about a station. Example is what to type, or null when it happens on the site.</summary>
public sealed record StationInfo(Station Station, string Name, string Text, string? Example = null)
{
    public static readonly IReadOnlyList<StationInfo> All =
    [
        new(Station.Token, "Token alın",
            "Git şifrenizi değil, bir erişim token'ı ister. Hesabım sayfasından oluşturun. Kaybolursa yalnızca onu iptal edersiniz."),
        new(Station.Clone, "Clone'layın",
            "Clone, repoyu bütün geçmişiyle bilgisayarınıza indirir. Artık internet olmadan da çalışabilirsiniz.",
            "git clone <repo adresi>"),
        new(Station.Push, "Push'layın",
            "Commit değişikliği kendi bilgisayarınızda kaydeder. Push, commit'lerinizi sunucuya gönderir.",
            "git add .\ngit commit -m \"Ne yaptığınız\"\ngit push"),
        new(Station.Branch, "Branch açın",
            "Branch, ana hattan ayrılan bir yan hattır. Yeni bir işi orada denersiniz; main etkilenmez.",
            "git switch -c yeni-is\ngit push -u origin yeni-is"),
        new(Station.Commit, "Bir commit'i inceleyin",
            "Commit listesinde bir mesaja tıklayın. Yeşil satırlar eklenen, kırmızılar silinen satırlardır."),
        new(Station.Preview, "Merge'i önizleyin",
            "Branch listesindeki \"Merge önizle\", hiçbir şeyi değiştirmeden sonucu ve conflict'leri gösterir."),
        new(Station.Merge, "Merge edin",
            "Merge, yan hattı ana hatta bağlar. --no-ff, bağlandığı yeri geçmişte bir aktarma durağı olarak bırakır.",
            "git switch main\ngit pull\ngit merge --no-ff yeni-is\ngit push"),
        new(Station.Tag, "Etiket koyun",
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
