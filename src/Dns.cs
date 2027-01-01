using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace W5lf
{
    /// <summary>DNS mesajının ihtiyacımız olan kısmı.</summary>
    public sealed class DnsMessage
    {
        public const int A = 1, AAAA = 28, SVCB = 64, HTTPS = 65;

        public int Id, Flags, Type, Class, QuestionEnd;
        public string Name;
        public int Rcode { get { return Flags & 15; } }

        public static DnsMessage Parse(byte[] d, int len)
        {
            if (len < 17) throw new InvalidDataException("DNS mesajı kısa");
            if (U16(d, 4) != 1) throw new InvalidDataException("DNS soru sayısı");
            int p = 12;
            string name = ReadName(d, len, ref p);
            if (p + 4 > len) throw new InvalidDataException("DNS sorusu eksik");
            return new DnsMessage { Id = U16(d, 0), Flags = U16(d, 2), Name = name, Type = U16(d, p), Class = U16(d, p + 2), QuestionEnd = p + 4 };
        }

        public static byte[] BuildQuery(string name, int type, int id)
        {
            var m = new MemoryStream();
            W16(m, id); W16(m, 0x0100); W16(m, 1); W16(m, 0); W16(m, 0); W16(m, 0);
            foreach (string label in name.Split('.'))
            {
                byte[] b = Encoding.ASCII.GetBytes(label);
                m.WriteByte((byte)b.Length);
                m.Write(b, 0, b.Length);
            }
            m.WriteByte(0);
            W16(m, type); W16(m, 1);
            return m.ToArray();
        }

        /// <summary>Soruyu aynen geri yazar; adres verilirse tek A kaydı ekler.</summary>
        public static byte[] BuildReply(byte[] query, DnsMessage q, int rcode, IPAddress address, int ttl)
        {
            var m = new MemoryStream();
            W16(m, q.Id); W16(m, 0x8080 | (q.Flags & 0x0100) | rcode); W16(m, 1); W16(m, address == null ? 0 : 1); W16(m, 0); W16(m, 0);
            m.Write(query, 12, q.QuestionEnd - 12);
            if (address != null)
            {
                W16(m, 0xC00C); W16(m, A); W16(m, 1); W16(m, ttl >> 16); W16(m, ttl & 0xFFFF); W16(m, 4);
                m.Write(address.GetAddressBytes(), 0, 4);
            }
            return m.ToArray();
        }

        public static List<IPAddress> ReadAddresses(byte[] d, int len, out int ttl)
        {
            DnsMessage q = Parse(d, len);
            var list = new List<IPAddress>();
            ttl = 300;
            int p = q.QuestionEnd;
            for (int i = U16(d, 6); i > 0; i--)
            {
                ReadName(d, len, ref p);
                if (p + 10 > len) throw new InvalidDataException("DNS kaydı eksik");
                int type = U16(d, p), size = U16(d, p + 8);
                long t = ((uint)U16(d, p + 4) << 16) | (uint)U16(d, p + 6);
                p += 10;
                if (p + size > len) throw new InvalidDataException("DNS kaydı eksik");
                if (type == A && size == 4)
                {
                    list.Add(new IPAddress(new[] { d[p], d[p + 1], d[p + 2], d[p + 3] }));
                    ttl = (int)Math.Min(ttl, t);
                }
                p += size;
            }
            return list;
        }

        static string ReadName(byte[] d, int len, ref int p)
        {
            var sb = new StringBuilder();
            int pos = p, jumps = 0;
            bool jumped = false;
            while (true)
            {
                if (pos >= len) throw new InvalidDataException("DNS adı eksik");
                int n = d[pos];
                if ((n & 0xC0) == 0xC0)
                {
                    if (pos + 1 >= len || ++jumps > 20) throw new InvalidDataException("DNS adı bozuk");
                    if (!jumped) p = pos + 2;
                    jumped = true;
                    pos = ((n & 0x3F) << 8) | d[pos + 1];
                    continue;
                }
                if (n > 63) throw new InvalidDataException("DNS adı bozuk");
                pos++;
                if (n == 0) break;
                if (pos + n > len || sb.Length + n > 254) throw new InvalidDataException("DNS adı bozuk");
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.ASCII.GetString(d, pos, n));
                pos += n;
            }
            if (!jumped) p = pos;
            return sb.ToString().ToLowerInvariant();
        }

        static int U16(byte[] d, int i) { return (d[i] << 8) | d[i + 1]; }
        static void W16(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    }
}
