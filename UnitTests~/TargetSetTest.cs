using System;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.ndmf.preview;
using NUnit.Framework;
using UnityEngine;

namespace UnitTests
{
    public class TargetSetTest : TestBase
    {
        [Test]
        public void EmptyGroupDoesNotDropValidTargets()
        {
            var renderer = CreateRoot("target").AddComponent<SkinnedMeshRenderer>();
            var groups = ImmutableList.Create(RenderGroup.For(Array.Empty<Renderer>()), RenderGroup.For(renderer));

            var stages = ResolveStages(groups);

            Assert.That(stages.Single().Groups.Single().Renderers, Is.EqualTo(new[] { renderer }));
        }

        [Test]
        public void FilterWithOnlyEmptyGroupsHasNoActiveStage()
        {
            var empty = RenderGroup.For(Array.Empty<Renderer>());

            Assert.That(ResolveStages(ImmutableList.Create(empty, empty)), Is.Empty);
        }

        private static ImmutableList<TargetSet.Stage> ResolveStages(ImmutableList<RenderGroup> groups)
        {
            var filter = new TestRenderFilter { GetTargetGroupsFunc = _ => groups };
            var targets = new TargetSet(ImmutableList.Create<IRenderFilter>(filter), ImmutableHashSet<Renderer>.Empty, null);
            return targets.ResolveActiveStages(new ComputeContext("test targets"));
        }
    }
}
