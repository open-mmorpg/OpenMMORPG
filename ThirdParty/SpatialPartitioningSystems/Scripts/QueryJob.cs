using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace Insthync.SpatialPartitioningSystems
{
    public struct SpatialQuery
    {
        public SpatialObjectShape Shape;
        public float3 Center;
        // Sphere only
        public float Radius;
        // Box only
        public float3 Extents;
    }

    /// <summary>
    /// Runs every query of a pass in one job. Query i writes the ids of the objects it found to index i of Results.
    /// </summary>
    [BurstCompile]
    public struct QueryJob : IJobParallelFor
    {
        [ReadOnly] public NativeParallelMultiHashMap<int, SpatialObject> CellToObjects;
        [ReadOnly] public NativeArray<SpatialQuery> Queries;
        public NativeStream.Writer Results;
        public float CellSize;
        public float3 WorldMin;
        public int GridSizeX;
        public int GridSizeY;
        public int GridSizeZ;
        public bool DisableXAxis;
        public bool DisableYAxis;
        public bool DisableZAxis;

        public void Execute(int index)
        {
            Results.BeginForEachIndex(index);
            SpatialQuery query = Queries[index];
            float3 center = new float3(
                DisableXAxis ? 0 : query.Center.x,
                DisableYAxis ? 0 : query.Center.y,
                DisableZAxis ? 0 : query.Center.z);
            bool isSphere = query.Shape == SpatialObjectShape.Sphere;
            if (isSphere && query.Radius < 0f)
            {
                Results.EndForEachIndex();
                return;
            }
            float radiusSquared = query.Radius * query.Radius;
            float3 extents = isSphere ? new float3(query.Radius) : new float3(
                DisableXAxis ? 0 : query.Extents.x,
                DisableYAxis ? 0 : query.Extents.y,
                DisableZAxis ? 0 : query.Extents.z);
            float3 queryMin = center - extents;
            float3 queryMax = center + extents;
            int3 minCell = QueryFunctions.GetCellIndex(queryMin, WorldMin, CellSize, DisableXAxis, DisableYAxis, DisableZAxis);
            int3 maxCell = QueryFunctions.GetCellIndex(queryMax, WorldMin, CellSize, DisableXAxis, DisableYAxis, DisableZAxis);

            // Objects outside the configured bounds are stored in the nearest edge cell.
            int3 lastCell = new int3(GridSizeX - 1, GridSizeY - 1, GridSizeZ - 1);
            minCell = math.clamp(minCell, int3.zero, lastCell);
            maxCell = math.clamp(maxCell, int3.zero, lastCell);

            for (int z = minCell.z; z <= maxCell.z; z++)
            {
                for (int y = minCell.y; y <= maxCell.y; y++)
                {
                    for (int x = minCell.x; x <= maxCell.x; x++)
                    {
                        int flatIndex = QueryFunctions.GetFlatIndex(new int3(x, y, z), GridSizeX, GridSizeY);
                        if (!CellToObjects.TryGetFirstValue(flatIndex, out SpatialObject spatialObject, out var iterator))
                            continue;
                        do
                        {
                            // Each object is stored in exactly one cell.
                            float3 position = spatialObject.position;
                            bool inside = isSphere
                                ? math.distancesq(center, position) <= radiusSquared
                                : math.all(position >= queryMin & position <= queryMax);
                            if (inside)
                                Results.Write(spatialObject.objectId);
                        }
                        while (CellToObjects.TryGetNextValue(out spatialObject, ref iterator));
                    }
                }
            }
            Results.EndForEachIndex();
        }
    }
}
