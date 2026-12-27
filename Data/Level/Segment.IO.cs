using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace LibDescent.Data
{
    public partial class Segment
    {
        public static Segment FromXML(XElement element)
        {
            if (element.Name != "Segment")
            {
                throw new InvalidDataException("Element is not a Segment.");
            }
            var vertices = element.Element("Vertices").Elements("Vertex");
            var sides = element.Element("Sides").Elements("Side");

            var segment = new Segment((uint)sides.Count(), (uint)vertices.Count());
            vertices.ToList().ConvertAll(v => new LevelVertex(
                double.Parse(v.Attribute("x").Value),
                double.Parse(v.Attribute("y").Value),
                double.Parse(v.Attribute("z").Value))
            ).CopyTo(segment.Vertices);
            sides.ToList().ConvertAll(s =>
            {
                var sideNum = sides.ToList().IndexOf(s);
                var uvls = s.Element("Uvls").Elements("Uvl");
                var side = new Side(segment, (uint)sideNum);
                uvls.ToList().ConvertAll(uvl => new Uvl(
                    double.Parse(uvl.Attribute("u").Value, CultureInfo.InvariantCulture),
                    double.Parse(uvl.Attribute("v").Value, CultureInfo.InvariantCulture),
                    double.Parse(uvl.Attribute("l").Value, CultureInfo.InvariantCulture))
                ).CopyTo(side.Uvls);
                return side;
            }).CopyTo(segment.Sides);

            return segment;
        }
    }

    /// <summary>
    /// Shared logic for reading non-cubic segments from D2X-XL levels (version 25+) and DLE extended block
    /// files (.blx). Both store 8 vertex ids per segment, with ids above 0xFFF7 marking slots removed by
    /// collapsing an edge (the specific id is an optional hint to the replacement slot). Each side contains
    /// a list of segment vertex ids and UVLs for each distinct vertex, both padded for unused slots.
    /// </summary>
    internal static class CollapsedSegmentLoadHelper
    {
        public const ushort MaxRealVertexId = 0xFFF7;
        public const byte NoCorner = 0xFF;

        /// <summary>
        /// Works out which slot each collapsed (null) vertex slot of the segment was merged into and points it
        /// at that slot's vertex, so that the derived side vertices reproduce the vertex lists from the file.
        /// Tries the hint written by DLE first if present, then searches assignments along cube edges.
        /// </summary>
        /// <returns>
        /// True if a combination of edge collapses was found that matched the vertex lists; false otherwise.
        /// </returns>
        public static bool TryResolveCollapsedSlots(Segment segment, ushort[] rawVertexIds, byte[][] sideVertexSlots)
        {
            int[] collapsed = Enumerable.Range(0, Segment.MaxVertices).Where(i => segment.Vertices[i] == null).ToArray();
            // A segment needs at least 4 different vertices to be valid.
            if (collapsed.Length > Segment.MaxVertices - 4)
            {
                return false;
            }

            var original = (LevelVertex[])segment.Vertices.Clone();

            // Build a list of candidate merge targets for each collapsed slot (the DLE hint first,
            // then neighboring vertices along cube edges).
            int[][] candidates = collapsed.Select(slot =>
            {
                var list = new List<int>();
                int hint = 0xFFFF - rawVertexIds[slot];
                if (hint >= 0 && hint < Segment.MaxVertices && hint != slot)
                {
                    list.Add(hint);
                }
                list.AddRange(Segment.GetCubeEdgeNeighborSlots(slot).Where(n => !list.Contains(n)));
                return list.ToArray();
            }).ToArray();

            var choice = new int[collapsed.Length];
            var mergeInto = new int[Segment.MaxVertices];
            while (true)
            {
                for (int i = 0; i < collapsed.Length; i++)
                {
                    mergeInto[collapsed[i]] = candidates[i][choice[i]];
                }

                // Try this combination and see if it works
                if (TryApplyCollapse(segment, original, collapsed, mergeInto) &&
                    SideVerticesMatch(segment, sideVertexSlots) && segment.IsValidShape(out _))
                {
                    return true;
                }

                // Move to the next combination. This works like an odometer: increment the choice
                // for the first collapsed slot, and when we run out, reset it to 0 and increment
                // the next slot's choice, and so on.
                int k = 0;
                while (k < choice.Length && ++choice[k] == candidates[k].Length)
                {
                    choice[k++] = 0;
                }
                if (k == choice.Length)
                {
                    // No combination worked; restore the original vertices.
                    Array.Copy(original, segment.Vertices, Segment.MaxVertices);
                    return false;
                }
            }
        }

        private static bool TryApplyCollapse(Segment segment, LevelVertex[] original, int[] collapsed, int[] mergeInto)
        {
            foreach (int slot in collapsed)
            {
                // Follow the chain until we reach a slot that still has a vertex.
                int target = slot;
                for (int depth = 0; original[target] == null; depth++)
                {
                    if (depth > Segment.MaxVertices)
                    {
                        return false; // The chain loops back on itself.
                    }
                    target = mergeInto[target];
                }
                segment.Vertices[slot] = original[target];
            }
            return true;
        }

        private static bool SideVerticesMatch(Segment segment, byte[][] sideVertexSlots)
        {
            foreach (var side in segment.Sides)
            {
                byte[] fileSlots = sideVertexSlots[side.SideNum];
                LevelVertex[] distinctVertices = side.DistinctVertices;
                // Since the side vertex lists are contiguous in the file, the effective length is
                // the offset of the first one that is 0xFF
                int fileCount = Array.IndexOf(fileSlots, NoCorner);
                if (fileCount < 0)
                {
                    fileCount = fileSlots.Length;
                }

                // Now check that the lists from the file match what's in the segment
                if (fileCount != distinctVertices.Length || fileSlots.Take(fileCount).Any(s => s >= Segment.MaxVertices))
                {
                    return false;
                }
                // The order must be the same, but the file may start at a different vertex. This happens
                // when DLE removes the first one from its list. So find where the file's list starts.
                int start = Array.IndexOf(distinctVertices, segment.Vertices[fileSlots[0]]);
                if (start < 0)
                {
                    return false;
                }
                for (int i = 0; i < fileCount; i++)
                {
                    if (segment.Vertices[fileSlots[i]] != distinctVertices[(start + i) % fileCount])
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Copies a side's texture coordinates (UVLs) from the file. If the segment has collapsed slots, the
        /// file lists one UVL for each entry in the side's vertex slot list, in the same order. The model
        /// keeps one UVL per vertex slot, so collapsed slots share the UVL of the slot they merged into.
        /// </summary>
        /// <param name="side">The side to update. Its segment's vertices must already be set.</param>
        /// <param name="fileUvls">The UVLs in the order they appear in the file being loaded.</param>
        /// <param name="fileSlots">
        /// The side's vertex slot list from the file, or null if the segment has no collapsed slots,
        /// in which case the UVLs will be copied without mapping.
        /// </param>
        public static void SetSideUvls(Side side, Uvl[] fileUvls, byte[] fileSlots)
        {
            for (int p = 0; p < side.VertexSlotCount; p++)
            {
                int index = p;
                if (fileSlots != null)
                {
                    index = Array.FindIndex(fileSlots,
                        s => s < Segment.MaxVertices && side.Segment.Vertices[s] == side.GetVertex(p));
                }
                side.Uvls[p] = fileUvls[index];
            }
        }
    }
}
