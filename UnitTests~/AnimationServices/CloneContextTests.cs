using nadena.dev.ndmf.animator;
using NUnit.Framework;
using UnityEditor.Animations;
using UnityEngine;

#if NDMF_VRCSDK3_AVATARS
using VRC.SDK3.Avatars.Components;
#endif

namespace UnitTests.AnimationServices
{
    public class CloneContextTests : TestBase
    {
#if NDMF_VRCSDK3_AVATARS
        private class TestPlatform : IPlatformAnimatorBindings
        {
            public object innateKey;

            public void VirtualizeStateBehaviour(CloneContext context, StateMachineBehaviour behaviour)
            {
                innateKey = context.ActiveInnateLayerKey;
            }
        }
        
        [Test]
        public void TestInnateKeyOverride()
        {
            var controller = new AnimatorController();
            var sm = new AnimatorStateMachine();
            sm.behaviours = new[] { ScriptableObject.CreateInstance<VRCAnimatorLayerControl>() };
            controller.layers = new[] { new AnimatorControllerLayer { stateMachine = sm } };

            var p = new TestPlatform();
            var context = new CloneContext(p);
            context.Clone(controller, "hello, world");
            
            Assert.AreEqual("hello, world", p.innateKey);
        }
#endif

        [Test]
        public void DistinctScopeRestoresPriorCloneCache()
        {
            var context = new CloneContext(GenericPlatformAnimatorBindings.Instance);
            var source = new AnimationClip();
            var originalClone = context.Clone(source);

            using (context.PushDistinctScope())
            {
                Assert.AreNotSame(originalClone, context.Clone(source));
            }

            Assert.AreSame(originalClone, context.Clone(source));
        }

        [Test]
        public void NestedDistinctScopeDoesNotFlushOuterWorkIntoItsCache()
        {
            var context = new CloneContext(GenericPlatformAnimatorBindings.Instance);
            var source = TrackObject(new AnimationClip());
            var originalClone = context.Clone(source);
            VirtualClip deferredClone = null;

            context.GetOrClone(new object(), (ctx, _) =>
            {
                ctx.DeferCall(() => deferredClone = ctx.Clone(source));
                using (ctx.PushDistinctScope())
                {
                    ctx.Clone(source);
                }

                return new object();
            });

            Assert.AreSame(originalClone, deferredClone);
        }

        [Test]
        public void OverrideControllerTransitionTargetsCommittedLayerRoot()
        {
            var controller = TrackObject(new AnimatorController());
            var root = TrackObject(new AnimatorStateMachine { name = "Locomotion" });
            var nested = TrackObject(root.AddStateMachine("Nested"));
            var source = TrackObject(nested.AddState("Source"));
            TrackObject(source.AddTransition(root));
            controller.layers = new[] { new AnimatorControllerLayer { stateMachine = root } };
            var overrideController = TrackObject(new AnimatorOverrideController(controller));

            var context = new CloneContext(GenericPlatformAnimatorBindings.Instance);
            var commitContext = new CommitContext(context.PlatformBindings);
            try
            {
                var committed = commitContext.CommitObject(context.Clone(overrideController));
                var committedRoot = committed.layers[0].stateMachine;
                var committedSource = committedRoot.stateMachines[0].stateMachine.states[0].state;
                Assert.AreSame(committedRoot, committedSource.transitions[0].destinationStateMachine);
            }
            finally
            {
                commitContext.DestroyAllImmediate();
            }
        }
    }
}