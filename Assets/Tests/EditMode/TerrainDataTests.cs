using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CoupledSim.Tests
{
    /// <summary>The maps' terrain files (Tools/terrain_height.py) themselves.</summary>
    public class TerrainDataTests
    {
        /// <summary>No strip across a map lies at one height: that is a sheet of the source left out (the south of
        /// Wellington was flat at sea level so, 50 m under The Terrace), not land.</summary>
        [Test]
        public void NoMapHasAStripWithoutHeights()
        {
            var files = Directory.GetFiles(Path.Combine(Application.streamingAssetsPath, "Maps"), "*.height.bin.gz");
            Assert.That(files.Length, Is.GreaterThan(10));
            var bad = files.Select(f => (map: Path.GetFileName(f).Split('.')[0], strips: Strips(f))).Where(m => m.strips > 0)
                .Select(m => $"{m.map}: {m.strips} rows or columns at one height").ToList();
            Assert.That(bad, Is.Empty, string.Join("; ", bad));
        }

        static int Strips(string file)
        {
            using var r = new BinaryReader(new BufferedStream(new GZipStream(File.OpenRead(file), CompressionMode.Decompress), 1 << 16));
            r.ReadBytes(4 + 2 * 8 + 3 * 4);   // "HGT1", the centre, x0, z0 and the step
            int nx = r.ReadInt32(), nz = r.ReadInt32();
            r.ReadBytes(r.ReadInt32());   // the source's credit
            bool[] row = Enumerable.Repeat(true, nz).ToArray(), column = Enumerable.Repeat(true, nx).ToArray();
            var first = new float[nx];
            for (int j = 0; j < nz; j++)
            {
                float start = 0;
                for (int i = 0; i < nx; i++)
                {
                    float h = r.ReadSingle();
                    if (i == 0) start = h; else if (h != start) row[j] = false;
                    if (j == 0) first[i] = h; else if (h != first[i]) column[i] = false;
                }
            }
            return row.Count(b => b) + column.Count(b => b);
        }
    }
}
