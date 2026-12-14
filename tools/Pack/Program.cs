// Comprime o agy.exe em Brotli (agy.br) + grava o SHA-256 (agy.sha256) para o build embutir no .exe.
using System.IO.Compression;
using System.Security.Cryptography;

if (args.Length < 2) { Console.Error.WriteLine("uso: Pack <agy.exe> <pasta-saida>"); return 1; }
string src = args[0], dir = args[1];
Directory.CreateDirectory(dir);
string br = Path.Combine(dir, "agy.br"), shaFile = Path.Combine(dir, "agy.sha256");

string sha;
using (var f = File.OpenRead(src)) sha = Convert.ToHexString(SHA256.HashData(f));
if (File.Exists(br) && File.Exists(shaFile) && File.ReadAllText(shaFile).Trim() == sha)
{
    Console.WriteLine("Motor ja comprimido (sem mudancas).");
    return 0;
}
Console.WriteLine("Comprimindo o motor com Brotli (pode levar um minuto)...");
using (var i = File.OpenRead(src))
using (var o = File.Create(br))
using (var b = new BrotliStream(o, CompressionLevel.Optimal))
    i.CopyTo(b, 1 << 20);
File.WriteAllText(shaFile, sha);
Console.WriteLine($"OK: {new FileInfo(br).Length / 1048576} MB");
return 0;
