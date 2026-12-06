<#
.SYNOPSIS
    Generates ball.ico from the same ball shader the program uses for its tray icon.

.DESCRIPTION
    The tray icon is painted at runtime by Ball.RenderBall() (a small pseudo-3D sphere:
    diffuse + specular + rim light + a soft ellipse shadow). This script ports that shader
    verbatim so the exe icon, the tray icon and the ball on screen all look the same.

    Run it from the repository root:

        pwsh -File tools/make-icon.ps1

    It rewrites ball.ico (referenced by <ApplicationIcon> in BouncingBall.csproj) and a
    preview.png for eyeballing the result.
#>
[CmdletBinding()]
param(
    [string] $OutFile = (Join-Path $PSScriptRoot '..\ball.ico'),
    [string] $PreviewFile = (Join-Path $PSScriptRoot '..\icon-preview.png')
)

$ErrorActionPreference = 'Stop'

$source = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

public static class BallIconGen
{
    // ------------------------------------------------------------------
    //  shader: port of Ball.RenderBall() in BouncingBall.cs
    // ------------------------------------------------------------------
    static void Render(int d, byte[] argb)   // argb: straight 0xAARRGGBB, row-major top-down
    {
        int pad = (int)Math.Round(d * 3.0 / 32.0);
        if (pad < 1) pad = 1;
        double radius = d / 2.0 - pad;

        double cx = pad + radius;
        double cy = pad + radius;

        double lx = -0.42, ly = -0.55, lz = 0.72;
        double ln = Math.Sqrt(lx * lx + ly * ly + lz * lz);
        lx /= ln; ly /= ln; lz /= ln;
        double hx = lx, hy = ly, hz = lz + 1.0;
        double hn = Math.Sqrt(hx * hx + hy * hy + hz * hz);
        hx /= hn; hy /= hn; hz /= hn;

        for (int y = 0; y < d; y++)
        {
            for (int x = 0; x < d; x++)
            {
                double dxp = x + 0.5 - cx;
                double dyp = y + 0.5 - cy;
                double dist = Math.Sqrt(dxp * dxp + dyp * dyp);

                double sx = dxp / (radius * 0.95);
                double sy = (dyp - radius * 1.02) / (radius * 0.30);
                double sh = 1.0 - (sx * sx + sy * sy);
                double shadowA = sh > 0 ? 0.26 * Math.Pow(sh, 1.4) : 0.0;

                double a = 0, rr = 0, gg = 0, bb = 0;
                if (dist <= radius + 0.5)
                {
                    double aa = radius + 0.5 - dist;
                    if (aa > 1.0) aa = 1.0;
                    if (aa > 0)
                    {
                        double nx = dxp / radius;
                        double ny = dyp / radius;
                        double nz2 = 1.0 - nx * nx - ny * ny;
                        if (nz2 < 0) nz2 = 0;
                        double nz = Math.Sqrt(nz2);

                        double diff = nx * lx + ny * ly + nz * lz;
                        if (diff < 0) diff = 0; else if (diff > 1) diff = 1;
                        double t = Math.Pow(diff, 0.85);

                        rr = 14 + (150 - 14) * t;
                        gg = 52 + (215 - 52) * t;
                        bb = 120 + (255 - 120) * t;

                        double sp = nx * hx + ny * hy + nz * hz;
                        if (sp < 0) sp = 0; else if (sp > 1) sp = 1;
                        double spec = Math.Pow(sp, 30) * 220;
                        rr += spec; gg += spec; bb += spec;

                        double rim = Math.Pow(1 - nz, 4) * 0.5;
                        rr += 26 * rim; gg += 58 * rim; bb += 92 * rim;

                        a = aa;
                    }
                }

                if (rr > 255) rr = 255;
                if (gg > 255) gg = 255;
                if (bb > 255) bb = 255;

                // the program stores premultiplied BGRA; icons want straight alpha
                double fa = a + shadowA * (1 - a);
                double pr = bb * a + 24 * shadowA * (1 - a);   // b
                double pg = gg * a + 24 * shadowA * (1 - a);   // g
                double pb = rr * a + 24 * shadowA * (1 - a);   // r

                byte ba = 0, br = 0, bg = 0, bbl = 0;
                if (fa > 0)
                {
                    ba = (byte)Math.Min(255.0, Math.Round(fa * 255.0));
                    br = (byte)Math.Min(255.0, Math.Round(pb / fa));
                    bg = (byte)Math.Min(255.0, Math.Round(pg / fa));
                    bbl = (byte)Math.Min(255.0, Math.Round(pr / fa));
                }
                argb[(y * d + x) * 4 + 0] = ba;
                argb[(y * d + x) * 4 + 1] = br;
                argb[(y * d + x) * 4 + 2] = bg;
                argb[(y * d + x) * 4 + 3] = bbl;
            }
        }
    }

    // ------------------------------------------------------------------
    //  ICO container
    // ------------------------------------------------------------------
    static byte[] Dib(int d, byte[] argb)
    {
        int maskStride = ((d + 31) / 32) * 4;
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms))
        {
            w.Write(40);              // biSize
            w.Write(d);               // biWidth
            w.Write(d * 2);           // biHeight (XOR + AND)
            w.Write((short)1);        // biPlanes
            w.Write((short)32);       // biBitCount
            w.Write(0);               // biCompression = BI_RGB
            w.Write(d * d * 4);       // biSizeImage
            w.Write(0); w.Write(0); w.Write(0); w.Write(0);

            for (int y = d - 1; y >= 0; y--)      // bottom-up: B G R A
            {
                for (int x = 0; x < d; x++)
                {
                    int i = (y * d + x) * 4;
                    w.Write(argb[i + 3]);   // B
                    w.Write(argb[i + 2]);   // G
                    w.Write(argb[i + 1]);   // R
                    w.Write(argb[i + 0]);   // A
                }
            }
            for (int y = 0; y < d; y++) w.Write(new byte[maskStride]);   // AND mask: unused with 32bpp
            w.Flush();
            return ms.ToArray();
        }
    }

    static uint[] _crcTable;
    static uint Crc(byte[] data)
    {
        if (_crcTable == null)
        {
            _crcTable = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                _crcTable[n] = c;
            }
        }
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data) crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    static void Chunk(Stream s, string type, byte[] payload)
    {
        byte[] len = BitConverter.GetBytes(payload.Length);
        Array.Reverse(len);
        s.Write(len, 0, 4);

        byte[] head = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(head, 0, 4);
        s.Write(payload, 0, payload.Length);

        byte[] crcInput = new byte[4 + payload.Length];
        Buffer.BlockCopy(head, 0, crcInput, 0, 4);
        Buffer.BlockCopy(payload, 0, crcInput, 4, payload.Length);
        byte[] crc = BitConverter.GetBytes(Crc(crcInput));
        Array.Reverse(crc);
        s.Write(crc, 0, 4);
    }

    /// <summary>32bpp RGBA PNG, stored as a proper zlib stream.</summary>
    static byte[] Png(int d, byte[] argb)
    {
        byte[] raw = new byte[d * (d * 4 + 1)];
        for (int y = 0; y < d; y++)
        {
            raw[y * (d * 4 + 1)] = 0;   // filter: none
            for (int x = 0; x < d; x++)
            {
                int i = (y * d + x) * 4;
                int o = y * (d * 4 + 1) + 1 + x * 4;
                raw[o + 0] = argb[i + 1];   // R
                raw[o + 1] = argb[i + 2];   // G
                raw[o + 2] = argb[i + 3];   // B
                raw[o + 3] = argb[i + 0];   // A
            }
        }

        byte[] deflated;
        using (MemoryStream ms = new MemoryStream())
        {
            using (DeflateStream ds = new DeflateStream(ms, CompressionLevel.Optimal, true))
                ds.Write(raw, 0, raw.Length);
            deflated = ms.ToArray();
        }

        // zlib wrapper: 0x78 0x01 + deflate + adler32
        byte[] zlib = new byte[deflated.Length + 6];
        zlib[0] = 0x78; zlib[1] = 0x01;
        Buffer.BlockCopy(deflated, 0, zlib, 2, deflated.Length);

        uint a1 = 1, a2 = 0;
        foreach (byte b in raw)
        {
            a1 = (a1 + b) % 65521;
            a2 = (a2 + a1) % 65521;
        }
        uint adler = (a2 << 16) | a1;
        zlib[zlib.Length - 4] = (byte)(adler >> 24);
        zlib[zlib.Length - 3] = (byte)(adler >> 16);
        zlib[zlib.Length - 2] = (byte)(adler >> 8);
        zlib[zlib.Length - 1] = (byte)adler;

        using (MemoryStream ms = new MemoryStream())
        {
            byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            ms.Write(sig, 0, sig.Length);

            byte[] ihdr = new byte[13];
            ihdr[0] = 0; ihdr[1] = 0; ihdr[2] = (byte)(d >> 8); ihdr[3] = (byte)d;
            ihdr[4] = 0; ihdr[5] = 0; ihdr[6] = (byte)(d >> 8); ihdr[7] = (byte)d;
            ihdr[8] = 8;    // bit depth
            ihdr[9] = 6;    // colour type RGBA
            ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
            Chunk(ms, "IHDR", ihdr);
            Chunk(ms, "IDAT", zlib);
            Chunk(ms, "IEND", new byte[0]);
            return ms.ToArray();
        }
    }

    public static byte[] Build(int[] sizes, out byte[] preview)
    {
        List<byte[]> images = new List<byte[]>();
        byte[] prev = null;

        foreach (int d in sizes)
        {
            byte[] argb = new byte[d * d * 4];
            Render(d, argb);
            images.Add(d >= 256 ? Png(d, argb) : Dib(d, argb));
            if (d == 256 || prev == null) prev = Png(d, argb);
        }
        preview = prev;

        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms))
        {
            w.Write((short)0);              // reserved
            w.Write((short)1);              // type: icon
            w.Write((short)sizes.Length);   // count
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int d = sizes[i];
                w.Write((byte)(d >= 256 ? 0 : d));   // width  (0 means 256)
                w.Write((byte)(d >= 256 ? 0 : d));   // height
                w.Write((byte)0);   // palette
                w.Write((byte)0);   // reserved
                w.Write((short)1);  // planes
                w.Write((short)32); // bpp
                w.Write(images[i].Length);
                w.Write(offset);
                offset += images[i].Length;
            }
            foreach (byte[] img in images) w.Write(img);
            w.Flush();
            return ms.ToArray();
        }
    }
}
'@

Add-Type -TypeDefinition $source -Language CSharp

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$preview = $null
$ico = [BallIconGen]::Build($sizes, [ref] $preview)

$outFull = [IO.Path]::GetFullPath($OutFile)
[IO.File]::WriteAllBytes($outFull, $ico)
[IO.File]::WriteAllBytes([IO.Path]::GetFullPath($PreviewFile), $preview)

"ball.ico   {0} bytes, sizes {1}" -f $ico.Length, ($sizes -join ',')
"preview    $PreviewFile"
