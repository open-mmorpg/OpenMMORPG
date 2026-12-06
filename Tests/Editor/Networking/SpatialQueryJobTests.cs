using System.Collections.Generic;
using Insthync.SpatialPartitioningSystems;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;

namespace OpenMMORPG.Tests
{
    /// <summary>
    /// The interest manager runs all of a pass's sphere and box queries in one job; each query's
    /// results are read back by the index it was added at.
    /// </summary>
    [Category(TestCategories.Logic)]
    public class SpatialQueryJobTests
    {
        private JobifiedGridSpatialPartitioningSystem _system;

        [SetUp]
        public void SetUp()
        {
            _system = new JobifiedGridSpatialPartitioningSystem(new Bounds(Vector3.zero, Vector3.one * 100f), 10f, 16, false, true, false);
            _system.ClearObjects();
            _system.AddObjectToGrid(new SpatialObject() { objectId = 1, position = new Vector3(0f, 0f, 0f) });
            _system.AddObjectToGrid(new SpatialObject() { objectId = 2, position = new Vector3(8f, 0f, 0f) });
            _system.AddObjectToGrid(new SpatialObject() { objectId = 3, position = new Vector3(30f, 0f, 30f) });
            _system.UpdateGrid();
        }

        [TearDown]
        public void TearDown()
        {
            _system.Dispose();
        }

        private static List<uint> Read(NativeStream.Reader results, int index)
        {
            List<uint> ids = new List<uint>();
            int count = results.BeginForEachIndex(index);
            for (int i = 0; i < count; ++i)
                ids.Add(results.Read<uint>());
            results.EndForEachIndex();
            return ids;
        }

        [Test]
        public void EachQueryGetsTheObjectsInItsShape()
        {
            _system.ClearQueries();
            int near = _system.AddSphereQuery(Vector3.zero, 5f);
            int both = _system.AddSphereQuery(Vector3.zero, 10f);
            int farBox = _system.AddBoxQuery(new Vector3(30f, 0f, 30f), new Vector3(2f, 2f, 2f));
            int none = _system.AddSphereQuery(Vector3.zero, -1f);
            _system.ScheduleQueries();

            NativeStream.Reader results = _system.GetQueryResults();

            Assert.That(Read(results, near), Is.EquivalentTo(new uint[] { 1 }));
            Assert.That(Read(results, both), Is.EquivalentTo(new uint[] { 1, 2 }));
            Assert.That(Read(results, farBox), Is.EquivalentTo(new uint[] { 3 }));
            Assert.That(Read(results, none), Is.Empty);
        }

        [Test]
        public void APassWithNoQueriesRuns()
        {
            _system.ClearQueries();
            _system.ScheduleQueries();

            Assert.DoesNotThrow(() => _system.GetQueryResults());
        }
    }
}
