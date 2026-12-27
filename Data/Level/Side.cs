using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace LibDescent.Data
{
    public enum Edge
    {
        Right,
        Bottom,
        Left,
        Top
    }

    public enum TriangulationType
    {
        None,
        Tri012_230,
        Tri013_123
    }

    public enum OverlayRotation
    {
        Rotate0 = 0,
        Rotate90 = 1,
        Rotate180 = 2,
        Rotate270 = 3
    }

    public class Side
    {
        public const int MaxVertices = 4;

        public Side(Segment parent, uint sideNum)
        {
            Segment = parent;
            SideNum = sideNum;
            Uvls = new Uvl[MaxVertices];
        }

        public Wall Wall { get; set; }
        public Segment ConnectedSegment { get; set; }
        public ushort BaseTextureIndex { get; set; }
        public ushort OverlayTextureIndex { get; set; }
        public OverlayRotation OverlayRotation { get; set; }
        public Uvl[] Uvls { get; }
        public DynamicLight DynamicLight { get; set; }
        public AnimatedLight AnimatedLight { get; set; }

        // Indicates if this side is the end of an exit tunnel (only valid in D1 and D2 levels)
        public bool Exit { get; set; } = false;

        #region Read-only convenience properties
        public Segment Segment { get; }

        public uint SideNum { get; }

        public FixVector Center
        {
            get
            {
                LevelVertex[] vertices = DistinctVertices;
                return new FixVector(
                    x: vertices.Average(v => v.X),
                    y: vertices.Average(v => v.Y),
                    z: vertices.Average(v => v.Z)
                    );
            }
        }

        public TriangulationType Triangulation
        {
            get
            {
                LevelVertex[] distinctVertices = DistinctVertices;
                if (distinctVertices.Length < 3)
                    throw new InvalidOperationException($"Illegal vertex count {distinctVertices.Length}");
                else if (distinctVertices.Length == 3)
                    return TriangulationType.None;

                var vertices = distinctVertices.ToList().ConvertAll(v => (Vector3)v.Location);
                var triangle012 = Plane.CreateFromVertices(vertices[0], vertices[1], vertices[2]);
                double dot = Vector3.Dot(triangle012.Normal, vertices[3] - vertices[1]);
                if (Math.Abs(dot) < 0.0001)
                    return TriangulationType.None;
                else if (dot > 0)
                    return TriangulationType.Tri012_230;
                else
                    return TriangulationType.Tri013_123;
            }
        }

        public FixVector Normal
        {
            get
            {
                var normals = Normals;
                return (normals.Item1 + normals.Item2).Normalize();
            }
        }

        public Tuple<FixVector, FixVector> Normals
        {
            get
            {
                Tuple<FixVector, FixVector> result;
                var vertices = DistinctVertices.ToList().ConvertAll(v => (Vector3)v.Location);
                switch (Triangulation)
                {
                    case TriangulationType.None:
                        {
                            var normal = Plane.CreateFromVertices(vertices[0], vertices[1], vertices[2]).Normal;
                            result = new Tuple<FixVector, FixVector>(normal, normal);
                        }
                        break;

                    case TriangulationType.Tri012_230:
                        {
                            var normal1 = Plane.CreateFromVertices(vertices[0], vertices[1], vertices[2]).Normal;
                            var normal2 = Plane.CreateFromVertices(vertices[2], vertices[3], vertices[0]).Normal;
                            result = new Tuple<FixVector, FixVector>(normal1, normal2);
                        }
                        break;

                    case TriangulationType.Tri013_123:
                        {
                            var normal1 = Plane.CreateFromVertices(vertices[0], vertices[1], vertices[3]).Normal;
                            var normal2 = Plane.CreateFromVertices(vertices[1], vertices[2], vertices[3]).Normal;
                            result = new Tuple<FixVector, FixVector>(normal1, normal2);
                        }
                        break;

                    default:
                        throw new InvalidOperationException("Received bad value from Triangulation property");
                }
                return result;
            }
        }

        // Indicates if there is a visible texture on this side
        public bool IsVisible => (ConnectedSegment == null) || (Wall != null && Wall.Type != WallType.Open);

        /// <summary>
        /// The number of vertex slots on this side. This is always 4, even if some of the slots
        /// share a vertex (see <see cref="DistinctVertices"/>).
        /// </summary>
        public int VertexSlotCount => MaxVertices;

        #endregion

        /// <summary>
        /// Gets the vertex at a given slot (0-3) of this side, in cube order.
        /// </summary>
        public LevelVertex GetVertex(int v) => Segment.GetVertex(SideNum, v);

        #region Non-cubic segment support

        /// <summary>
        /// Gets the slots (0-3) of this side's distinct vertices, in winding order.
        /// For a side of a cubic segment this is always { 0, 1, 2, 3 }. When slots share a vertex
        /// because an edge has been collapsed, only the first slot with that vertex is included.
        /// D2X-XL levels may start at a different vertex, but share the same order otherwise.
        /// </summary>
        public int[] GetDistinctVertexSlots()
        {
            var slots = new List<int>(MaxVertices);
            for (int p = 0; p < VertexSlotCount; p++)
            {
                LevelVertex vertex = GetVertex(p);
                if (!slots.Any(q => GetVertex(q) == vertex))
                {
                    slots.Add(p);
                }
            }
            return slots.ToArray();
        }

        /// <summary>
        /// Gets this side's distinct vertices, in winding order.
        /// </summary>
        public LevelVertex[] DistinctVertices => Array.ConvertAll(GetDistinctVertexSlots(), p => GetVertex(p));

        /// <summary>
        /// The number of distinct vertices of this side: 4 (quad), 3 (triangle), or 2/1 if the side has been
        /// collapsed to a line or point.
        /// </summary>
        public int DistinctVertexCount => GetDistinctVertexSlots().Length;

        /// <summary>
        /// True if this side has been collapsed to a line or point, i.e. has no area.
        /// Degenerate sides cannot be textured, connected to another segment, or have walls.
        /// </summary>
        public bool IsDegenerate => DistinctVertexCount < 3;

        /// <summary>
        /// True if the given edge of this side has been collapsed (both its ends are the same vertex).
        /// </summary>
        public bool IsEdgeCollapsed(Edge edge)
        {
            return GetVertex((int)edge) == GetVertex(((int)edge + 1) % VertexSlotCount);
        }

        /// <summary>
        /// Finds the vertex slot on this side at which a real (not collapsed) edge starts from the
        /// vertex specified.
        /// Returns -1 if the vertex is not on this side, or if the side has been collapsed to a point.
        /// </summary>
        internal int FindEdgeStart(LevelVertex vertex)
        {
            for (int p = 0; p < VertexSlotCount; p++)
            {
                if (GetVertex(p) == vertex && !IsEdgeCollapsed((Edge)p))
                {
                    return p;
                }
            }
            return -1;
        }

        #endregion

        // Slow, consider optimizing if it's needed often
        internal LevelVertex[] GetAllVertices()
        {
            LevelVertex[] vertices = new LevelVertex[VertexSlotCount];
            for (int v = 0; v < vertices.Length; v++)
            {
                vertices[v] = GetVertex(v);
            }
            return vertices;
        }

        /// <summary>
        /// Finds the side opposite to this side in the current segment.
        /// </summary>
        /// <returns>The side opposite to this side in the current segment.</returns>
        public Side GetOppositeSide() => Segment.GetOppositeSide(SideNum);

        /// <summary>
        /// Finds the side of a neighboring segment that is joined to this side, if any.
        /// </summary>
        /// <returns>The side joined to this side, or null if this side is not joined.</returns>
        public Side GetJoinedSide()
        {
            return ConnectedSegment?.Sides.FirstOrDefault(otherSide => IsJoinedTo(otherSide));
        }

        internal bool IsJoinedTo(Side otherSide, bool checkVertices = true)
        {
            if (otherSide.ConnectedSegment != Segment)
            {
                return false;
            }

            if (checkVertices)
            {
                if (DistinctVertexCount != otherSide.DistinctVertexCount)
                {
                    return false;
                }

                // Do a vertex test to handle cases where multiple sides are joined (the segment will be illegal,
                // but we still want predictable behavior)
                foreach (LevelVertex otherVertex in otherSide.DistinctVertices)
                {
                    if (!DistinctVertices.Contains(otherVertex))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Finds the first side that is joined to this side at a given edge, with no filtering.
        /// Because there is no filtering, the neighboring side will always be in the same segment.
        /// </summary>
        /// <param name="atEdge">The edge of this side to search from.</param>
        /// <returns>A tuple containing the neighboring side and the edge at which it is attached to this side.</returns>
        public (Side side, Edge edge) GetNeighbor(Edge atEdge) => Segment.GetSideNeighbor(SideNum, atEdge);

        /// <summary>
        /// Finds the first visible side that is joined to this side at a given edge, filtered by a specified condition.
        /// </summary>
        /// <param name="atEdge">The edge of this side to search from.</param>
        /// <param name="predicate">A predicate that tests whether a given side meets the required criteria.</param>
        /// <returns>A tuple containing the neighboring side and the edge at which it is attached to this side,
        /// or null if no such neighboring side exists.</returns>
        public (Side side, Edge edge)? GetNeighbor(Edge atEdge, Func<Side, bool> predicate)
        {
            var sideToTest = this;
            var edgeToTest = atEdge;
            if (IsEdgeCollapsed(atEdge))
            {
                // No real edge here (non-cubic segment), so nothing is attached to it
                return null;
            }

            do
            {
                var nextNeighbor = sideToTest.Segment.GetSideNeighbor(sideToTest.SideNum, edgeToTest);
                if (predicate(nextNeighbor.side))
                {
                    return nextNeighbor;
                }

                // Navigate to neighboring segment
                var nextSideToTest = nextNeighbor.side.GetJoinedSide();
                if (nextSideToTest == null)
                {
                    return null;
                }

                // Find matching edge
                var firstEdgeVertex = sideToTest.GetVertex((int)edgeToTest);
                sideToTest = nextSideToTest;
                edgeToTest = (Edge)nextSideToTest.FindEdgeStart(firstEdgeVertex);
                if ((int)edgeToTest == -1)
                {
                    // Vertex not found in joined face - this is a geometry error
                    return null;
                }
            } while (sideToTest.Segment != Segment);

            // Side has no neighbor that matches the predicate
            return null;
        }

        /// <summary>
        /// Finds the first visible side that is joined to this side at a given edge, if any.
        /// </summary>
        /// <param name="atEdge">The edge of this side to search from.</param>
        /// <returns>A tuple containing the neighboring side and the edge at which it is attached to this side,
        /// or null if no such neighboring side exists.</returns>
        public (Side side, Edge edge)? GetVisibleNeighbor(Edge atEdge) => GetNeighbor(atEdge, side => side.IsVisible);

        public IEnumerable<LevelVertex> GetSharedVertices(Side other)
        {
            return DistinctVertices.Where(v => v.ConnectedSides.Any(item => item.side == other));
        }
    }
}
