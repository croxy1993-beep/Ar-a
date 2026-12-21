using System;
using System.Collections.Generic;
using System.Text;

namespace Aria;

public static class WavEnvelope
{
    /// <summary>WAV verisinden 40 ms'lik ses seviyesi eğrisi (0..1) çıkarır; dudak hareketi için.</summary>
    public static float[] Compute(byte[] wav, int stepMs = 40)
    {
        int pos = 12, rate = 22050, channels = 1, dataStart = -1, dataLen = 0;
        while (pos + 8 <= wav.Length)
        {
            var id = Encoding.ASCII.GetString(wav, pos, 4);
            int len = BitConverter.ToInt32(wav, pos + 4);
            if (id == "fmt " && pos + 16 <= wav.Length) { channels = BitConverter.ToInt16(wav, pos + 10); rate = BitConverter.ToInt32(wav, pos + 12); }
            else if (id == "data") { dataStart = pos + 8; dataLen = Math.Min(len, wav.Length - dataStart); break; }
            pos += 8 + len + (len & 1);
        }
        if (dataStart < 0 || rate <= 0) return Array.Empty<float>();
        int bpf = 2 * Math.Max(1, channels);
        int frames = dataLen / bpf;
        int step = Math.Max(1, rate * stepMs / 1000);
        var res = new List<float>();
        double max = 1;
        for (int f = 0; f < frames; f += step)
        {
            double sum = 0; int n = 0;
            for (int i = f; i < Math.Min(f + step, frames); i++)
            {
                short s = BitConverter.ToInt16(wav, dataStart + i * bpf);
                sum += (double)s * s; n++;
            }
            double rms = n > 0 ? Math.Sqrt(sum / n) : 0;
            res.Add((float)rms);
            max = Math.Max(max, rms);
        }
        for (int i = 0; i < res.Count; i++) res[i] = (float)Math.Clamp(res[i] / max * 1.4, 0, 1);
        return res.ToArray();
    }
}
