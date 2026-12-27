/*
    Copyright (c) 2019 SaladBadger

    Permission is hereby granted, free of charge, to any person obtaining a copy
    of this software and associated documentation files (the "Software"), to deal
    in the Software without restriction, including without limitation the rights
    to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
    copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in all
    copies or substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
    IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
    FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
    AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
    LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
    SOFTWARE.
*/

using System;
using System.Collections.Generic;
using System.Linq;

namespace LibDescent.Data
{
    public enum SegSide
    {
        Left,
        Up,
        Right,
        Down,
        Back,
        Front,
    }

    public enum SegFunction
    {
        None = 0,
        FuelCenter = 1,
        RepairCenter = 2,
        Reactor = 3,
        MatCenter = 4,
        BlueGoal = 5, // Descent 2
        RedGoal = 6, // Descent 2
        BlueTeamStart = 7, // D2X-XL
        RedTeamStart = 8, // D2X-XL
        WindTunnel = 9, // D2X-XL
        SkyBox = 10, // D2X-XL
        PowerupCenter = 11, // D2X-XL
    }

    public partial class Segment
    {
        public const int MaxSides = 6;
        public const int MaxVertices = 8;
        private static readonly int[,] SideVerts = { { 7, 6, 2, 3 }, { 0, 4, 7, 3 }, { 0, 1, 5, 4 }, { 2, 6, 5, 1 }, { 4, 5, 6, 7 }, { 3, 2, 1, 0 } };
        private static readonly int[] OppositeSideTable = { 2, 3, 0, 1, 5, 4 };
        private static readonly int[,] SideNeighborTable = { { 4, 3, 5, 1 }, { 2, 4, 0, 5 }, { 5, 3, 4, 1 }, { 0, 4, 2, 5 }, { 2, 3, 0, 1 }, { 0, 3, 2, 1 } };
        // This is basically the index of vertex n+1 in the corresponding row in SideVerts, but it's awkward to calculate that so let's just cache it
        private static readonly int[,] EdgeNeighborTable = { { 2, 0, 0, 2 }, { 3, 3, 3, 3 }, { 2, 2, 0, 0 }, { 1, 1, 1, 1 }, { 2, 1, 0, 1 }, { 2, 3, 0, 3 } };

        private byte special;

        public Side[] Sides { get; }
        public LevelVertex[] Vertices { get; }
        public IMatCenter MatCenter { get; set; }
        public SegFunction Function
        {
            get => (SegFunction)special;
            set => special = (byte)value;
        }
        public Fix Light { get; set; }

        /// <summary>
        /// Used by Descent 2 for ambient sounds.
        /// Values stored in level data are ignored/overwritten.
        /// </summary>
        public byte Flags { get; set; }

        #region Read-only convenience properties
        /// <summary>
        /// The segment's distinct (non-overlapping) vertices.
        /// There are normally eight, but degenerate or D2X-XL segments can have fewer.
        /// </summary>
        public IEnumerable<LevelVertex> DistinctVertices => Vertices.Distinct();
        public FixVector Center
        {
            get
            {
                List<LevelVertex> vertices = DistinctVertices.ToList();
                return new FixVector(
                    x: vertices.Average(v => v.X),
                    y: vertices.Average(v => v.Y),
                    z: vertices.Average(v => v.Z)
                    );
            }
        }
        // The length of the bimedian of the front and back sides
        public Fix Length => (GetSide(SegSide.Back).Center - GetSide(SegSide.Front).Center).Mag();
        // The length of the bimedian of the left and right sides
        public Fix Width => (GetSide(SegSide.Left).Center - GetSide(SegSide.Right).Center).Mag();
        // The length of the bimedian of the top and bottom sides
        public Fix Height => (GetSide(SegSide.Up).Center - GetSide(SegSide.Down).Center).Mag();
        #endregion

        public Segment(uint numSides = MaxSides, uint numVertices = MaxVertices)
        {
            Sides = new Side[numSides];
            Vertices = new LevelVertex[numVertices];
        }

        public Side GetSide(SegSide side) => Sides[(int)side];

        public IEnumerable<LevelVertex> GetSharedVertices(Segment other)
        {
            return DistinctVertices.Where(v => v.ConnectedSegments.Any(item => item.segment == other));
        }

        internal LevelVertex GetVertex(uint sideNum, int vertexNum) => Vertices[SideVerts[sideNum, vertexNum]];

        /// <summary>
        /// Retrieves the given vertex's "slot", i.e. its index in the segment's Vertices array.
        /// </summary>
        internal static int GetSideVertexSlot(uint sideNum, int vertexNum) => SideVerts[sideNum, vertexNum];

        internal Side GetOppositeSide(uint sideNum) => Sides[OppositeSideTable[sideNum]];

        internal (Side side, Edge edge) GetSideNeighbor(uint sideNum, Edge atEdge)
        {
            var tableResult = (Sides[SideNeighborTable[sideNum, (int)atEdge]], (Edge)EdgeNeighborTable[sideNum, (int)atEdge]);
            if (IsCubic)
            {
                return tableResult;
            }

            // Non-cubic segment: the neighbor from the table may have been collapsed, in which case
            // the real neighbor is whichever other non-degenerate side shares this edge.
            // Find it by vertex pair.
            var side = Sides[sideNum];
            if (side.IsEdgeCollapsed(atEdge))
            {
                throw new ArgumentException($"Side {sideNum} edge {(int)atEdge} is collapsed and has no neighbor.");
            }
            var a = side.GetVertex((int)atEdge);
            var b = side.GetVertex(((int)atEdge + 1) % side.VertexSlotCount);
            foreach (var other in Sides)
            {
                if (other == side || other.IsDegenerate)
                {
                    continue;
                }
                for (int p = 0; p < other.VertexSlotCount; p++)
                {
                    var c = other.GetVertex(p);
                    var d = other.GetVertex((p + 1) % other.VertexSlotCount);
                    if (c == b && d == a)
                    {
                        return (other, (Edge)p);
                    }
                }
            }
            // This likely means the segment is not a legal shape
            throw new InvalidOperationException($"Could not find neighbor for side {sideNum} edge {(int)atEdge}.");
        }

        #region Non-cubic segment support (D2X-XL)

        // For each vertex slot, the three slots joined to it by an edge of the cube.
        private static readonly int[][] CubeEdgeNeighborSlots =
        {
            new[] { 1, 3, 4 }, new[] { 0, 2, 5 }, new[] { 1, 3, 6 }, new[] { 2, 0, 7 },
            new[] { 5, 7, 0 }, new[] { 4, 6, 1 }, new[] { 5, 7, 2 }, new[] { 6, 4, 3 },
        };

        // Returns a reference and not a copy for performance, so callers must not change the returned array.
        // (readonly methods are not available in this version of C#)
        internal static int[] GetCubeEdgeNeighborSlots(int slot)
        {
            return CubeEdgeNeighborSlots[slot];
        }

        public bool IsCubic => Vertices.Distinct().Count() == MaxVertices;

        /// <summary>
        /// Gets the lowest-numbered vertex slot holding the same vertex as the given slot.
        /// For a cubic segment this is the slot itself.
        /// </summary>
        public int GetPrimarySlot(int slot) => Array.IndexOf(Vertices, Vertices[slot]);

        /// <summary>
        /// Checks that the segment is a shape that D2X-XL can handle:
        /// <list type="bullet">
        /// <item>Slots may only share a vertex if the edges and slots that connect them also share it</item>
        /// <item>At least four sides must have non-zero area</item>
        /// <item>Degenerate sides must not be joined or have walls</item>
        /// </list>
        /// </summary>
        /// <param name="reason">Why the shape is invalid, or null if it is valid.</param>
        public bool IsValidShape(out string reason)
        {
            reason = null;
            if (Vertices.Contains(null))
            {
                reason = "segment has unassigned vertex slots";
                return false;
            }

            foreach (var vertex in DistinctVertices)
            {
                List<int> slots = Enumerable.Range(0, MaxVertices).Where(i => Vertices[i] == vertex).ToList();
                if (slots.Count == 1)
                    continue;

                // The slots sharing this vertex must form a connected set along cube edges
                var reached = new HashSet<int> { slots[0] };
                var queue = new Queue<int>(reached);
                while (queue.Count > 0)
                {
                    foreach (var n in GetCubeEdgeNeighborSlots(queue.Dequeue()))
                    {
                        if (Vertices[n] == vertex && reached.Add(n))
                            queue.Enqueue(n);
                    }
                }
                if (reached.Count != slots.Count)
                {
                    reason = $"vertex slots {string.Join(", ", slots)} share a vertex but are not joined by collapsed edges";
                    return false;
                }
            }

            if (Sides.Count(s => !s.IsDegenerate) < 4)
            {
                reason = "fewer than 4 sides have non-zero area";
                return false;
            }

            foreach (var side in Sides.Where(s => s.IsDegenerate))
            {
                if (side.ConnectedSegment != null)
                {
                    reason = $"degenerate side {side.SideNum} is connected to another segment";
                    return false;
                }
                if (side.Wall != null)
                {
                    reason = $"degenerate side {side.SideNum} has a wall";
                    return false;
                }
            }
            return true;
        }

        #endregion
    }

    public enum SegOwner
    {
        Neutral = -1,
        Unowned = 0,
        BlueTeam = 1,
        RedTeam = 2,
    }

    /// <summary>
    /// Special properties of a D2X-XL segment. A segment can have any combination of these.
    /// </summary>
    [Flags]
    public enum SegProperties : byte
    {
        None = 0,
        Water = 1,
        Lava = 2,
        Blocked = 4,
        NoDamage = 8,
        Outdoors = 16, // DLE calls this "self illuminate"
        LightFog = 32,
        DenseFog = 64,
    }

    public class SegmentGroup : List<D2XXLSegment> { }

    public class D2XXLSegment : Segment
    {
        public SegOwner Owner { get; set; } = SegOwner.Neutral;
        public SegmentGroup Group { get; set; }
        public SegProperties Properties { get; set; }

        /// <summary>
        /// The amount of shield a player in this segment loses per second.
        /// </summary>
        public short ShieldDamage { get; set; }

        /// <summary>
        /// The amount of energy a player in this segment loses per second.
        /// </summary>
        public short EnergyDamage { get; set; }
    }
}
