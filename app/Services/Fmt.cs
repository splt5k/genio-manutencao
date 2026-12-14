namespace Genio.Services;

/// <summary>Formatação única de tamanhos para a interface: sempre com unidade, subindo de MB para GB e de GB para TB.</summary>
public static class Fmt
{
    private static string Num(string s) => s.Replace('.', ',');   // pt-BR (a build usa cultura invariante)

    public static string Mb(double mb) => mb >= 1024 ? Gb(mb / 1024) : Num($"{mb:0} MB");

    public static string Gb(double gb) =>
        gb >= 1024 ? Num($"{gb / 1024:0.##} TB") : Num($"{gb:0.#} GB");

    public static string Temp(double c) => Num($"{c:0} °C");
}
