using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JustGitNet.Pages;

// Also reached by failed posts, whose token may be the very thing that was wrong.
[IgnoreAntiforgeryToken]
[ResponseCache(NoStore = true)]
public sealed class ErrorModel : PageModel
{
    public int Code { get; private set; }

    public string Heading { get; private set; } = "";

    public string Explanation { get; private set; } = "";

    public void OnGet(int code) => Show(code);

    public void OnPost(int code) => Show(code);

    private void Show(int code)
    {
        Code = code;
        (Heading, Explanation) = code switch
        {
            400 => ("İstek işlenemedi", "Sayfayı yenileyip yeniden deneyin."),
            403 => ("Bunu yapma yetkiniz yok", "Yetki için repo sahibine veya yöneticiye başvurun."),
            404 => ("Sayfa bulunamadı", "Adres yanlış olabilir veya bu sayfayı görme yetkiniz olmayabilir."),
            >= 500 => ("Bir şeyler ters gitti", "Sorun sunucuda. Biraz sonra yeniden deneyin."),
            _ => ("İstek tamamlanamadı", "Ana sayfadan yeniden deneyin."),
        };
    }
}
