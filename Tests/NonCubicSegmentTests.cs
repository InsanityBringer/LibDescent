using LibDescent.Data;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;

namespace LibDescent.Tests
{
    /// <summary>
    /// Prototype tests for non-cubic (D2X-XL level version 25+) segments, modelled as cubes with collapsed edges.
    /// </summary>
    class NonCubicSegmentTests
    {
        private static D2XXLLevel LoadXLLevel()
        {
            HOGFile hogFile = new(TestUtils.GetResourceStream("d2x-xl.hog"));
            return D2XXLLevel.CreateFromStream(hogFile.GetLumpAsStream(6));
        }

        private static void AssertTopologyConsistent(Segment segment)
        {
            foreach (Side side in segment.Sides.Where(static s => !s.IsDegenerate))
            {
                Assert.That(side.Normal.Mag(), Is.EqualTo(1.0).Within(0.001), "normal should be well-defined");
                for (int e = 0; e < side.VertexSlotCount; e++)
                {
                    Edge edge = (Edge)e;
                    if (side.IsEdgeCollapsed(edge))
                    {
                        continue;
                    }
                    (Side neighbor, Edge neighborEdge) = side.GetNeighbor(edge);
                    Assert.IsFalse(neighbor.IsDegenerate, $"side {side.SideNum} edge {edge} has a degenerate neighbor");
                    Assert.AreEqual(side.GetVertex(e), neighbor.GetVertex(((int)neighborEdge + 1) % 4));
                    Assert.AreEqual(side.GetVertex((e + 1) % 4), neighbor.GetVertex((int)neighborEdge));
                }
            }
        }

        [Test]
        public void TestLoadedSegmentsAreCubic()
        {
            D2XXLLevel level = LoadXLLevel();
            Assert.IsTrue(level.Segments.All(static s => s.IsCubic));
            Assert.IsTrue(level.Segments.All(static s => s.Sides.All(static side => side.DistinctVertexCount == 4)));
        }

        [Test]
        public void TestCubeNeighborsUnchanged()
        {
            AssertTopologyConsistent(LoadXLLevel().Segments[0]);
        }

        private static string MakeBlxWedge(string collapsedId4, string collapsedId7)
        {
            // Segment 0 of test.blx turned into a wedge the way DLE does it: slot 4 merged into 0, slot 7 into 3
            string text = new StreamReader(TestUtils.GetResourceStream("test.blx")).ReadToEnd().Replace("\r\n", "\n");
            int end = text.IndexOf("segment 1\n");
            string seg0 = text[..end]
                .Replace("vertex ids 7 6 2 3", "vertex ids 3 6 2 255")
                .Replace("vertex ids 0 4 7 3", "vertex ids 0 3 255 255")
                .Replace("vertex ids 0 1 5 4", "vertex ids 0 1 5 255")
                .Replace("vertex ids 4 5 6 7", "vertex ids 0 5 6 3")
                .Replace("children -1 -1 -1 -1 1 -1", "children -1 -1 -1 -1 -1 -1")
                .Replace("  Vertex 4 0 0 0\n", $"  Vertex {collapsedId4} 0 0 0\n")
                .Replace("  Vertex 7 0 0 -1310720\n", $"  Vertex {collapsedId7} 0 0 0\n");
            return string.Concat(seg0, text.AsSpan(end));
        }

        [TestCase("65535", "65532")] // DLE's hints
        [TestCase("65528", "65528")] // misleading hints
        public void TestBlxWedge(string collapsedId4, string collapsedId7)
        {
            string text = MakeBlxWedge(collapsedId4, collapsedId7);
            ExtendedBlock block = ExtendedBlock.CreateFromStream(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(text)));
            Segment segment = block.Segments[0];
            Assert.AreEqual(6, segment.DistinctVertices.Count());
            Assert.AreSame(segment.Vertices[0], segment.Vertices[4]);
            Assert.AreSame(segment.Vertices[3], segment.Vertices[7]);
            Assert.AreEqual(new[] { 3, 2, 3, 4, 4, 4 }, segment.Sides.Select(s => s.DistinctVertexCount).ToArray());
            // Side 0 corners are slots 3, 6, 2; the file's first three uvls belong to them
            Side side0 = segment.Sides[0];
            Assert.AreEqual(Uvl.FromRawValues(0, 0, 10456).ToRawValues(), side0.Uvls[3].ToRawValues()); // slot 3 = position 3, shares slot 7's
            Assert.AreEqual(Uvl.FromRawValues(0, 0, 10456).ToRawValues(), side0.Uvls[0].ToRawValues());
            Assert.AreEqual(Uvl.FromRawValues(-2048, 0, 10261).ToRawValues(), side0.Uvls[1].ToRawValues());
        }

        [Test]
        public void TestBlxRejectsNonCollapse()
        {
            // Side 2 lists its corners in the opposite direction, which no edge collapse can produce
            string text = MakeBlxWedge("65535", "65532").Replace("vertex ids 0 1 5 255", "vertex ids 1 0 5 255");
            _ = Assert.Throws<InvalidDataException>(() =>
                ExtendedBlock.CreateFromStream(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(text))));
        }

        // The corner slots of each side of a cube, as listed in level files
        private static readonly byte[][] CubeSideSlots =
        [
            [7, 6, 2, 3], [0, 4, 7, 3], [0, 1, 5, 4],
            [2, 6, 5, 1], [4, 5, 6, 7], [3, 2, 1, 0]
        ];

        private static Segment CreateSegment()
        {
            Segment segment = new();
            for (int slot = 0; slot < Segment.MaxVertices; slot++)
            {
                int corner = slot % 4;
                segment.Vertices[slot] = new LevelVertex(corner is 1 or 2 ? 1 : 0, slot < 4 ? 1 : 0, corner >= 2 ? -1 : 0);
            }
            for (uint sideNum = 0; sideNum < Segment.MaxSides; sideNum++)
            {
                segment.Sides[sideNum] = new Side(segment, sideNum);
            }
            return segment;
        }

        /// <summary>
        /// Every way to collapse one edge of a cube, as (side, corner that is kept).
        /// The next corner of the side is the one removed. Each edge is on two sides, once in each direction.
        /// </summary>
        private static readonly int[][] AllSingleCollapses =
            [.. Enumerable.Range(0, 24).Select(static i => new[] { i / 4, i % 4 })];

        [TestCaseSource(nameof(AllSingleCollapses))]
        public void TestResolveDLECollapse(int sideNum, int corner)
        {
            byte kept = CubeSideSlots[sideNum][corner];
            byte removed = CubeSideSlots[sideNum][(corner + 1) % 4];

            // DLE deletes the removed slot from the lists of sides that have both slots, and moves the later
            // corners down. On other sides the kept slot takes its place.
            byte[][] fileSlots = CubeSideSlots.Select(slots => slots.Contains(kept)
                ? slots.Where(s => s != removed).Concat(new byte[] { 0xFF }).Take(4).ToArray()
                : slots.Select(s => s == removed ? kept : s).ToArray()).ToArray();

            var segment = CreateSegment();
            segment.Vertices[removed] = null;
            ushort[] rawVertexIds = Enumerable.Range(0, 8).Select(i => (ushort)i).ToArray();
            rawVertexIds[removed] = (ushort)(0xFFFF - kept);

            Assert.IsTrue(CollapsedSegmentLoadHelper.TryResolveCollapsedSlots(segment, rawVertexIds, fileSlots));
            Assert.AreSame(segment.Vertices[kept], segment.Vertices[removed]);

            foreach (Side side in segment.Sides)
            {
                // Give each corner in the file a U value that says which slot it belongs to
                byte[] slots = fileSlots[side.SideNum];
                CollapsedSegmentLoadHelper.SetSideUvls(side, [.. slots.Select(static s => new Uvl(s, 0, 0))], slots);
                for (int p = 0; p < 4; p++)
                {
                    int slot = CubeSideSlots[side.SideNum][p];
                    Assert.AreEqual(slot == removed ? kept : slot, (double)side.Uvls[p].U, $"side {side.SideNum} uvl {p}");
                }
            }
        }

        [Test]
        public void TestResolveRejectsTooManyCollapsedSlots()
        {
            Segment segment = CreateSegment();
            for (int slot = 3; slot < Segment.MaxVertices; slot++)
            {
                segment.Vertices[slot] = null;
            }
            LevelVertex[] before = [.. segment.Vertices];
            ushort[] rawVertexIds = [.. Enumerable.Repeat((ushort)0xFFFF, 8)];
            Assert.IsFalse(CollapsedSegmentLoadHelper.TryResolveCollapsedSlots(segment, rawVertexIds, CubeSideSlots));
            CollectionAssert.AreEqual(before, segment.Vertices);
        }

        private static void AssertSlot7MergedInto3(Segment segment, Uvl[] fileUvls0, Uvl[] fileUvls1)
        {
            Assert.AreEqual(7, segment.DistinctVertices.Count());
            Assert.AreSame(segment.Vertices[3], segment.Vertices[7]);

            // Side 0 (slots 7, 6, 2, 3) is listed as 6, 2, 3 in the file; slot 7 shares the uvl of slot 3
            Uvl[] expected0 = [fileUvls0[2], fileUvls0[0], fileUvls0[1], fileUvls0[2]];
            // Side 1 (slots 0, 4, 7, 3) is listed as 0, 4, 3
            Uvl[] expected1 = [fileUvls1[0], fileUvls1[1], fileUvls1[2], fileUvls1[2]];
            Assert.AreEqual(expected0.Select(uvl => uvl.ToRawValues()), segment.Sides[0].Uvls.Select(uvl => uvl.ToRawValues()));
            Assert.AreEqual(expected1.Select(uvl => uvl.ToRawValues()), segment.Sides[1].Uvls.Select(uvl => uvl.ToRawValues()));
        }

        [Test]
        public void TestBlxDLECollapse()
        {
            // Segment 0 of test.blx after DLE merges slot 7 into slot 3
            string text = new StreamReader(TestUtils.GetResourceStream("test.blx")).ReadToEnd().Replace("\r\n", "\n");
            int end = text.IndexOf("segment 1\n");
            text = string.Concat(text[..end]
                .Replace("vertex ids 7 6 2 3", "vertex ids 6 2 3 255")
                .Replace("vertex ids 0 4 7 3", "vertex ids 0 4 3 255")
                .Replace("vertex ids 4 5 6 7", "vertex ids 4 5 6 3")
                .Replace("children -1 -1 -1 -1 1 -1", "children -1 -1 -1 -1 -1 -1")
                .Replace("  Vertex 7 0 0 -1310720\n", "  Vertex 65532 0 0 0\n"), text.AsSpan(end));

            ExtendedBlock block = ExtendedBlock.CreateFromStream(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(text)));

            AssertSlot7MergedInto3(block.Segments[0],
                [Uvl.FromRawValues(0, 0, 10456), Uvl.FromRawValues(-2048, 0, 10261), Uvl.FromRawValues(-2048, -2048, 27533)],
                [Uvl.FromRawValues(0, 0, 28040), Uvl.FromRawValues(0, 2048, 15289), Uvl.FromRawValues(-2048, 2048, 10612)]);
        }

        private static int FindBytes(byte[] data, byte[] pattern, int start)
        {
            for (int i = start; i <= data.Length - pattern.Length; i++)
            {
                if (data.Skip(i).Take(pattern.Length).SequenceEqual(pattern))
                {
                    return i;
                }
            }
            throw new InvalidOperationException("Pattern not found.");
        }

        [Test]
        public void TestLevelDLECollapse()
        {
            D2XXLLevel level = LoadXLLevel();
            Segment segment = level.Segments.First(s => s.IsCubic && s.Sides.All(side => side.Wall == null) &&
                s.Sides[0].ConnectedSegment == null && s.Sides[1].ConnectedSegment == null);
            int segmentNum = level.Segments.IndexOf(segment);
            for (short i = 0; i < 4; i++)
            {
                segment.Sides[0].Uvls[i] = Uvl.FromRawValues((short)(100 + i), 0, 0);
                segment.Sides[1].Uvls[i] = Uvl.FromRawValues((short)(200 + i), 0, 0);
            }

            byte[] data;
            using (MemoryStream stream = new())
            {
                level.WriteToStream(stream);
                data = stream.ToArray();
            }

            // Change the segment in the file the way DLE does when it merges slot 7 into slot 3
            var vertexIds = segment.Vertices.SelectMany(v => BitConverter.GetBytes((ushort)level.Vertices.IndexOf(v))).ToArray();
            int offset = FindBytes(data, vertexIds, 0);
            BitConverter.GetBytes((ushort)0xFFFC).CopyTo(data, offset + 7 * 2);
            offset += vertexIds.Length;
            byte[][] newSideSlots = [.. CubeSideSlots];
            newSideSlots[0] = [6, 2, 3, 0xFF];
            newSideSlots[1] = [0, 4, 3, 0xFF];
            newSideSlots[4] = [4, 5, 6, 3];
            for (int sideNum = 0; sideNum < Segment.MaxSides; sideNum++)
            {
                offset = FindBytes(data, CubeSideSlots[sideNum], offset);
                newSideSlots[sideNum].CopyTo(data, offset);
                offset += 4;
            }

            D2XXLLevel reloaded = D2XXLLevel.CreateFromStream(new MemoryStream(data));

            AssertSlot7MergedInto3(reloaded.Segments[segmentNum], segment.Sides[0].Uvls, segment.Sides[1].Uvls);
        }

        [Test]
        public void TestCubicUvlsKeepFileOrder()
        {
            Side side = CreateSegment().Sides[0];
            Uvl[] uvls = [.. Enumerable.Range(0, 4).Select(static i => new Uvl(i, 0, 0))];
            CollapsedSegmentLoadHelper.SetSideUvls(side, uvls, null);
            Assert.AreEqual(uvls.Select(static uvl => uvl.ToRawValues()), side.Uvls.Select(static uvl => uvl.ToRawValues()));
        }

        public enum Shape { Wedge, Pyramid }

        /// <summary>
        /// Turns a cube into a wedge or pyramid by merging slots directly, and disconnects it from its neighbors.
        /// Each side corner gets a different UVL, except that merged slots share one.
        /// </summary>
        private static void MakeShape(Segment segment, Shape shape)
        {
            foreach (Side side in segment.Sides.Where(s => s.ConnectedSegment != null))
            {
                foreach (Side otherSide in side.ConnectedSegment.Sides.Where(s => s.ConnectedSegment == segment))
                {
                    otherSide.ConnectedSegment = null;
                }
                side.ConnectedSegment = null;
            }

            // Pairs of (removed slot, kept slot). The wedge loses side 1, and the pyramid loses side 4.
            (int, int)[] merges = shape == Shape.Wedge ? [(4, 0), (7, 3)] : [(5, 4), (6, 4), (7, 4)];
            foreach ((int removed, int kept) in merges)
            {
                _ = segment.Vertices[removed].ConnectedSegments.RemoveAll(c => c.segment == segment);
                _ = segment.Vertices[removed].ConnectedSides.RemoveAll(c => c.side.Segment == segment);
                segment.Vertices[removed] = segment.Vertices[kept];
            }

            foreach (Side side in segment.Sides)
            {
                for (int p = 0; p < 4; p++)
                {
                    int slot = segment.GetPrimarySlot(CubeSideSlots[side.SideNum][p]);
                    side.Uvls[p] = Uvl.FromRawValues((short)((100 * side.SideNum) + slot), (short)slot, (ushort)(1000 + slot));
                }
            }
        }

        private static byte[] WriteLevel(Action<Stream> writeToStream)
        {
            using MemoryStream stream = new();
            writeToStream(stream);
            return stream.ToArray();
        }

        [Test]
        public void TestLevelRoundTrip([Values] Shape shape, [Values] bool useHints)
        {
            D2XXLLevel level = LoadXLLevel();
            Segment segment = level.Segments.First(s => s.Sides.All(side => side.Wall == null));
            int segmentNum = level.Segments.IndexOf(segment);
            MakeShape(segment, shape);

            byte[] data = WriteLevel(level.WriteToStream);
            if (!useHints)
            {
                // Replace DLE's hints with one that is wrong or useless for every slot
                ushort[] ids = Enumerable.Range(0, 8).Select(i => segment.GetPrimarySlot(i) == i
                    ? (ushort)level.Vertices.IndexOf(segment.Vertices[i])
                    : (ushort)(0xFFFF - segment.GetPrimarySlot(i))).ToArray();
                int offset = FindBytes(data, ids.SelectMany(BitConverter.GetBytes).ToArray(), 0);
                for (int slot = 0; slot < 8; slot++)
                {
                    if (segment.GetPrimarySlot(slot) != slot)
                    {
                        BitConverter.GetBytes((ushort)0xFFF8).CopyTo(data, offset + (slot * 2));
                    }
                }
            }
            D2XXLLevel reloaded = D2XXLLevel.CreateFromStream(new MemoryStream(data));

            Assert.AreEqual(level.Segments.Count, reloaded.Segments.Count);
            Assert.AreEqual(1, reloaded.Segments.Count(s => !s.IsCubic));
            Segment after = reloaded.Segments[segmentNum];
            for (int slot = 0; slot < 8; slot++)
            {
                Assert.AreEqual(segment.Vertices[slot].Location, after.Vertices[slot].Location, $"slot {slot}");
                Assert.AreEqual(segment.GetPrimarySlot(slot), after.GetPrimarySlot(slot), $"slot {slot}");
            }
            foreach (Side side in segment.Sides)
            {
                Assert.AreEqual(side.Uvls.Select(uvl => uvl.ToRawValues()),
                    after.Sides[side.SideNum].Uvls.Select(uvl => uvl.ToRawValues()), $"side {side.SideNum}");
            }

            // Saving the loaded level again must not change anything
            byte[] secondData = WriteLevel(reloaded.WriteToStream);
            CollectionAssert.AreEqual(secondData, WriteLevel(D2XXLLevel.CreateFromStream(new MemoryStream(secondData)).WriteToStream));
        }

        [Test]
        public void TestD2WriterRejectsNonCubic([Values] Shape shape)
        {
            D2Level level = D2Level.CreateFromStream(TestUtils.GetResourceStream("test.rl2"));
            Assert.DoesNotThrow(() => WriteLevel(level.WriteToStream));
            MakeShape(level.Segments[0], shape);
            var ex = Assert.Throws<InvalidOperationException>(() => WriteLevel(level.WriteToStream));
            StringAssert.Contains("not cubic", ex.Message);
        }

        [Test]
        public void TestValidShape([Values] Shape shape)
        {
            Segment segment = CreateSegment();
            Assert.IsTrue(segment.IsValidShape(out _));
            MakeShape(segment, shape);
            Assert.IsTrue(segment.IsValidShape(out string reason), reason);
        }

        [Test]
        public void TestInvalidShape()
        {
            // Slots 0 and 6 are at opposite corners of the cube, so no edge joins them
            Segment segment = CreateSegment();
            segment.Vertices[6] = segment.Vertices[0];
            Assert.IsFalse(segment.IsValidShape(out string reason));
            StringAssert.Contains("not joined by collapsed edges", reason);
        }

        private static bool NormalPointsOutward(Side side)
        {
            double dot = side.Normal.Dot(side.Center - side.Segment.Center);
            Assert.That(Math.Abs(dot), Is.GreaterThan(0.01), $"side {side.SideNum} normal");
            return dot > 0;
        }

        [Test]
        public void TestNonCubicNeighborsAndNormals([Values] Shape shape)
        {
            Segment segment = CreateSegment();
            bool outward = NormalPointsOutward(segment.Sides[0]);
            MakeShape(segment, shape);

            Assert.AreEqual(5, segment.Sides.Count(static s => !s.IsDegenerate));
            AssertTopologyConsistent(segment);
            foreach (Side side in segment.Sides.Where(static s => !s.IsDegenerate))
            {
                Assert.AreEqual(outward, NormalPointsOutward(side), $"side {side.SideNum}");
                for (int e = 0; e < 4; e++)
                {
                    Edge edge = (Edge)e;
                    var neighbor = side.GetNeighbor(edge, static s => true);
                    Assert.AreEqual(side.IsEdgeCollapsed(edge), neighbor == null, $"side {side.SideNum} edge {edge}");
                }
            }
        }

        // A level with several kinds of non-cubic segments, saved by DLE
        private static D2XXLLevel LoadDLELevel() => D2XXLLevel.CreateFromStream(TestUtils.GetResourceStream("xlsegtest.rl2"));

        private static D2XXLLevel RoundTrip(D2XXLLevel level) =>
            D2XXLLevel.CreateFromStream(new MemoryStream(WriteLevel(level.WriteToStream)));

        [Test]
        public void TestDLELevelShapes([Values] bool resave)
        {
            D2XXLLevel level = resave ? RoundTrip(LoadDLELevel()) : LoadDLELevel();

            // For each segment, the lowest slot that shares a vertex with each slot
            int[][] expectedSlots =
            [
                [0, 1, 2, 3, 4, 5, 6, 7], // cube
                [0, 1, 2, 3, 4, 4, 6, 6], // wedge
                [0, 0, 2, 3, 0, 0, 6, 6], // tetrahedron
                [0, 1, 2, 2, 4, 4, 6, 6],
                [0, 1, 2, 3, 4, 5, 6, 3], // one collapsed edge; the list for side 0 starts at a different corner
            ];
            Assert.AreEqual(expectedSlots.Length, level.Segments.Count);
            for (int i = 0; i < expectedSlots.Length; i++)
            {
                Segment segment = level.Segments[i];
                Assert.AreEqual(expectedSlots[i], Enumerable.Range(0, 8).Select(segment.GetPrimarySlot), $"segment {i}");
                Assert.IsTrue(segment.IsValidShape(out string reason), $"segment {i}: {reason}");
            }

            // Triangles, where two slots share one uvl
            AssertUvls(level.Segments[2].Sides[1], (1343, 431, 23674), (1343, 431, 23674), (0, 2048, 23953), (0, 0, 32768));
            AssertUvls(level.Segments[2].Sides[3], (0, -2048, 24084), (0, 0, 24051), (-2189, -1940, 28393), (-2189, -1940, 28393));
            AssertUvls(level.Segments[3].Sides[5], (2048, 1024, 32768), (2048, 1024, 32768), (0, 2048, 32768), (0, 0, 32768));
            AssertUvls(level.Segments[4].Sides[0], (-1024, 0, 23985), (0, 2048, 24051), (-2048, 2048, 24084), (-1024, 0, 23985));
        }

        private static void AssertUvls(Side side, params (int, int, int)[] expected)
        {
            Assert.AreEqual(expected, side.Uvls.Select(uvl => uvl.ToRawValues()).Select(raw => ((int)raw.u, (int)raw.v, (int)raw.l)));
        }

        [Test]
        public void TestSegmentSpecialData([Values] bool resave)
        {
            D2XXLLevel level = resave ? RoundTrip(LoadDLELevel()) : LoadDLELevel();
            foreach (Segment segment in level.Segments)
            {
                Assert.AreEqual(SegFunction.None, segment.Function);
                Assert.IsNull(segment.MatCenter);
                Assert.AreEqual(0, segment.Flags);
                Assert.AreEqual(0x1776C0, segment.Light.value);
            }
        }

        [Test]
        public void TestSegmentSpecialDataMatchesDLE()
        {
            // The last thing we write before the game data is 15 bytes for each segment
            D2XXLLevel level = LoadDLELevel();
            byte[] data = WriteLevel(level.WriteToStream);
            int size = 15 * level.Segments.Count;
            int gameDataOffset = BitConverter.ToInt32(data, 12);
            Assert.AreEqual(20, BitConverter.ToInt32(data, gameDataOffset + 151), "powerup matcen size with no matcens");
            byte[] expected = [0, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0xC0, 0x76, 0x17, 0];
            Assert.AreEqual(Enumerable.Repeat(expected, level.Segments.Count).SelectMany(b => b), data.Skip(gameDataOffset - size).Take(size));
        }

        [Test]
        public void TestSegmentSpecialDataRoundTrip()
        {
            D2XXLLevel level = LoadDLELevel();
            // Put the powerup matcen first, so that its place in the level's list is not its number in the file
            PowerupMatCenter powerupMatcen = new(level.Segments[1]);
            _ = powerupMatcen.SpawnedPowerupIds.Add(5);
            MatCenter robotMatcen = new(level.Segments[2]);
            _ = robotMatcen.SpawnedRobotIds.Add(7);
            level.MatCenters.Add(powerupMatcen);
            level.MatCenters.Add(robotMatcen);
            level.Segments[1].Function = SegFunction.PowerupCenter;
            level.Segments[1].MatCenter = powerupMatcen;
            level.Segments[2].Function = SegFunction.MatCenter;
            level.Segments[2].MatCenter = robotMatcen;
            level.Segments[3].Function = SegFunction.SkyBox;
            for (int i = 0; i < 4; i++)
            {
                D2XXLSegment segment = (D2XXLSegment)level.Segments[i];
                segment.Light = new Fix(1000 + i);
                segment.Flags = (byte)(i + 1);
                segment.Properties = SegProperties.Lava | (SegProperties)(16 << (i % 3));
                segment.ShieldDamage = (short)(300 + i);
                segment.EnergyDamage = (short)(-300 - i);
            }

            byte[] data = WriteLevel(level.WriteToStream);
            // The file stores the size of one matcen, separately for robot and powerup matcens
            int gameDataOffset = BitConverter.ToInt32(data, 12);
            Assert.AreEqual(20, BitConverter.ToInt32(data, gameDataOffset + 115), "robot matcen size");
            Assert.AreEqual(20, BitConverter.ToInt32(data, gameDataOffset + 151), "powerup matcen size");

            D2XXLLevel reloaded = D2XXLLevel.CreateFromStream(new MemoryStream(data));

            for (int i = 0; i < 4; i++)
            {
                D2XXLSegment before = (D2XXLSegment)level.Segments[i];
                D2XXLSegment after = (D2XXLSegment)reloaded.Segments[i];
                Assert.AreEqual(before.Function, after.Function, $"segment {i}");
                Assert.AreEqual(before.Light.value, after.Light.value, $"segment {i}");
                Assert.AreEqual(before.Flags, after.Flags, $"segment {i}");
                Assert.AreEqual(before.Properties, after.Properties, $"segment {i}");
                Assert.AreEqual(before.ShieldDamage, after.ShieldDamage, $"segment {i}");
                Assert.AreEqual(before.EnergyDamage, after.EnergyDamage, $"segment {i}");
            }
            Assert.IsNull(reloaded.Segments[0].MatCenter);
            Assert.IsNull(reloaded.Segments[3].MatCenter);
            Assert.AreSame(reloaded.Segments[1], reloaded.Segments[1].MatCenter.Segment);
            Assert.AreEqual(new uint[] { 5 }, ((PowerupMatCenter)reloaded.Segments[1].MatCenter).SpawnedPowerupIds);
            Assert.AreEqual(powerupMatcen.HitPoints.value, reloaded.Segments[1].MatCenter.HitPoints.value);
            Assert.AreEqual(powerupMatcen.Interval.value, reloaded.Segments[1].MatCenter.Interval.value);
            Assert.AreSame(reloaded.Segments[2], reloaded.Segments[2].MatCenter.Segment);
            Assert.AreEqual(new uint[] { 7 }, ((MatCenter)reloaded.Segments[2].MatCenter).SpawnedRobotIds);
        }
    }
}
