using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace W5lf
{
    public sealed class Chunk
    {
        public byte[] Data;
        public bool Ttl1; // parça yolda ölür, Windows onu sonra yeniden gönderir
        public bool Oob;  // sonuna sunucunun atladığı 1 baytlık acil veri eklenir
    }

    /// <summary>İlk TLS mesajını, site adı tek parçada görünmeyecek şekilde bölme yolları.</summary>
    public sealed class Strategy
    {
        public readonly string Name;
        readonly Func<ClientHello, List<Chunk>> plan;
        Strategy(string name, Func<ClientHello, List<Chunk>> plan) { Name = name; this.plan = plan; }

        public static readonly Strategy[] All =
        {
            new Strategy("kayit-parca", h => Segments(RecordsAt(h, Mid(h)), 5 + Mid(h))),
            new Strategy("parca", h => Segments(RecordsAt(h), 5 + Mid(h))),
            new Strategy("kayit", h => Segments(RecordsAt(h, Mid(h)))),
            new Strategy("parca2", h => Segments(RecordsAt(h), 1, 5 + Mid(h))),
            new Strategy("coklu-kayit", h => Segments(RecordsAt(h, Steps(h, 3)))),
            new Strategy("ters", h => First(Segments(RecordsAt(h), 5 + Mid(h)), true, false)),
            new Strategy("ters-kayit", h => First(Segments(RecordsAt(h, Mid(h)), 5 + Mid(h)), true, false)),
            new Strategy("acil", h => First(Segments(RecordsAt(h), 5 + Mid(h)), false, true)),
            new Strategy("acil-kayit", h => First(Segments(RecordsAt(h, Mid(h)), 5 + Mid(h)), false, true)),
            new Strategy("dogrudan", h => Segments(RecordsAt(h)))
        };

        public static Strategy Direct { get { return All[All.Length - 1]; } }
        public static Strategy Find(string name) { return All.FirstOrDefault(s => s.Name == name); }

        public List<Chunk> Plan(ClientHello h) { return plan(h); }

        // Adın ortası: "discord.com" -> "disco|rd.com"
        static int Mid(ClientHello h) { return h.SniOffset + Math.Max(1, h.SniLength / 2); }

        static int[] Steps(ClientHello h, int step)
        {
            var cuts = new List<int>();
            for (int i = h.SniOffset + 1; i < h.SniOffset + h.SniLength; i += step) cuts.Add(i);
            return cuts.ToArray();
        }

        /// <summary>Mesajı verilen yerlerden ayrı TLS kayıtlarına böler.</summary>
        static byte[] RecordsAt(ClientHello h, params int[] cuts)
        {
            var m = new MemoryStream();
            int from = 0;
            foreach (int to in cuts.Concat(new[] { h.Body.Length }))
            {
                while (from < to)
                {
                    int n = Math.Min(to - from, 16384);
                    m.Write(new byte[] { 0x16, 3, h.MinorVersion, (byte)(n >> 8), (byte)n }, 0, 5);
                    m.Write(h.Body, from, n);
                    from += n;
                }
            }
            return m.ToArray();
        }

        static List<Chunk> Segments(byte[] raw, params int[] cuts)
        {
            var list = new List<Chunk>();
            int from = 0;
            foreach (int to in cuts.Concat(new[] { raw.Length }))
            {
                byte[] part = new byte[to - from];
                Buffer.BlockCopy(raw, from, part, 0, part.Length);
                list.Add(new Chunk { Data = part });
                from = to;
            }
            return list;
        }

        static List<Chunk> First(List<Chunk> list, bool ttl1, bool oob)
        {
            list[0].Ttl1 = ttl1;
            list[0].Oob = oob;
            return list;
        }

        public async Task SendAsync(Socket s, ClientHello h)
        {
            s.NoDelay = true;
            List<Chunk> chunks = Plan(h);
            for (int i = 0; i < chunks.Count; i++)
            {
                Chunk c = chunks[i];
                if (c.Ttl1)
                {
                    short ttl = s.Ttl;
                    s.Ttl = 1;
                    s.Send(c.Data);
                    await Task.Delay(20).ConfigureAwait(false);
                    s.Ttl = ttl;
                }
                else if (c.Oob)
                {
                    s.Send(ClientHello.Join(c.Data, new byte[] { (byte)'w' }), SocketFlags.OutOfBand);
                }
                else s.Send(c.Data);
                if (i + 1 < chunks.Count) await Task.Delay(5).ConfigureAwait(false);
            }
        }
    }
}
