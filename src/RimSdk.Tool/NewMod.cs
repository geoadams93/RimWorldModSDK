using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace RimSdk.Tool;

/// <summary><c>rimsdk new</c>: creates a mod project from the embedded templates/mod files.</summary>
public static class NewMod
{
    public static int Run(string? name, Dictionary<string, string> opts, string sdkRoot)
    {
        if (string.IsNullOrWhiteSpace(name) || !Regex.IsMatch(name, "^[A-Za-z][A-Za-z0-9_]*$"))
            return Program.Fail("usage: rimsdk new <ModName> (letters, digits and '_', starting with a letter)");

        var output = Path.GetFullPath(opts.TryGetValue("output", out var o) ? o : Path.Combine(Directory.GetCurrentDirectory(), name));
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            return Program.Fail($"{output} already exists and is not empty.");

        var author = opts.TryGetValue("author", out var a) ? a : Environment.UserName;
        var authorId = Regex.Replace(author.ToLowerInvariant(), "[^a-z0-9]", "");
        if (authorId.Length == 0) authorId = "author";
        var packageId = opts.TryGetValue("package-id", out var p) ? p : $"{authorId}.{name.Replace("_", "").ToLowerInvariant()}";
        // The game's rules (ModMetaData.PackageIdFormatRegex); `dotnet build` checks them again.
        if (packageId.Length > 60 || !Regex.IsMatch(packageId, @"^[A-Za-z0-9]+(\.[A-Za-z0-9]+)+$") || packageId.Contains("ludeon", StringComparison.OrdinalIgnoreCase))
            return Program.Fail($"'{packageId}' can't be used as a package id. Pass --package-id with something like yourname.modname: letters, digits and single dots, at least one dot, at most 60 characters, without 'ludeon'.");

        // Relative path when the mod lives next to/inside the SDK checkout keeps the project portable.
        var rel = Path.GetRelativePath(output, sdkRoot).Replace('\\', '/');
        var sdkRef = rel.StartsWith("..", StringComparison.Ordinal) && rel.Count(c => c == '/') <= 4 ? "$(MSBuildThisFileDirectory)" + rel + "/" : sdkRoot.Replace('\\', '/').TrimEnd('/') + "/";

        var replacements = new Dictionary<string, string>
        {
            ["__MODNAME__"] = name,
            ["__NAMESPACE__"] = name,
            ["__PACKAGEID__"] = packageId,
            ["__AUTHOR__"] = author.Replace("\\", "\\\\").Replace("\"", "\\\""), // inside a C# string
            ["__SDKROOT__"] = sdkRef,
        };

        var asm = typeof(NewMod).Assembly;
        const string prefix = "templates/mod/";
        int count = 0;
        // %(RecursiveDir) uses '\' when the tool is built on Windows.
        foreach (var resource in asm.GetManifestResourceNames().Where(r => r.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal)))
        {
            var relPath = Replace(resource.Replace('\\', '/')[prefix.Length..], replacements);
            var target = Path.Combine(output, relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var stream = asm.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var text = Replace(reader.ReadToEnd(), replacements);
            File.WriteAllText(target, text, new UTF8Encoding(false));
            count++;
        }
        var texture = Path.Combine(output, "Textures", "Things", "Item", "ExampleIngot.png");
        Directory.CreateDirectory(Path.GetDirectoryName(texture)!);
        File.WriteAllBytes(texture, Png.Ingot(64));
        count++;

        Console.WriteLine($"rimsdk: created {name} ({packageId}) with {count} files in {output}");
        Console.WriteLine("Next steps:");
        Console.WriteLine($"  cd \"{output}\"");
        Console.WriteLine("  dotnet build                    # writes the packaged mod to dist/");
        Console.WriteLine("  dotnet build -p:Deploy=true     # ...and copies it into RimWorld/Mods");
        return 0;
    }

    private static string Replace(string text, Dictionary<string, string> replacements)
    {
        foreach (var (k, v) in replacements)
            text = text.Replace(k, v);
        return text;
    }
}

/// <summary>Tiny PNG encoder for the template's placeholder texture.</summary>
internal static class Png
{
    public static byte[] Ingot(int size)
    {
        var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            // A trapezoid "ingot" with a lighter top face.
            float fx = (x + 0.5f) / size, fy = (y + 0.5f) / size;
            bool body = fy > 0.35f && fy < 0.75f && fx > 0.12f + (0.75f - fy) * 0.2f && fx < 0.88f - (0.75f - fy) * 0.2f;
            bool top = fy > 0.25f && fy <= 0.35f && fx > 0.24f && fx < 0.76f;
            int i = (y * size + x) * 4;
            if (top) { rgba[i] = 120; rgba[i + 1] = 220; rgba[i + 2] = 235; rgba[i + 3] = 255; }
            else if (body) { rgba[i] = 40; rgba[i + 1] = 150; rgba[i + 2] = 190; rgba[i + 3] = 255; }
        }
        return Encode(size, size, rgba);
    }

    private static byte[] Encode(int w, int h, byte[] rgba)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new byte[13];
        WriteBE(ihdr, 0, w);
        WriteBE(ihdr, 4, h);
        ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
        Chunk(ms, "IHDR", ihdr);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
            {
                for (int y = 0; y < h; y++)
                {
                    z.WriteByte(0);
                    z.Write(rgba, y * w * 4, w * 4);
                }
            }
            Chunk(ms, "IDAT", raw.ToArray());
        }
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBE(len, 0, data.Length);
        s.Write(len);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = new byte[4];
        WriteBE(crc, 0, (int)Crc32(typeBytes.Concat(data).ToArray()));
        s.Write(crc);
    }

    private static void WriteBE(byte[] b, int o, int v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }
}
