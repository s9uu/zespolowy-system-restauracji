namespace Restauracja.Shared;

// Kuchnia widzi wszystko to, co klient, a do tego imię.
public class ZamowienieKuchniaDto : ZamowienieDto
{
    public string ImieKlienta { get; set; } = "";
}
