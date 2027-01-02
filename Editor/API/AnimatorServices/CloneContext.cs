#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace nadena.dev.ndmf.animator
{
    /// <summary>
    ///     The CloneContext keeps track of which virtual objects have been cloned from which original objects, and
    ///     therefore avoids double-cloning. It also keeps track of various context used during cloning, such as virtual
    ///     layer offsets.
    ///     Most users shouldn't use CloneContext directly; use the Clone wrappers in VirtualControllerContext instead.
    /// </summary>
    [PublicAPI]
    public sealed class CloneContext
    {
        public IPlatformAnimatorBindings PlatformBindings { get; private set; }
        private Dictionary<object, object> _clones = new();
        internal Dictionary<object, ObjectReference> NodeToReference = new();

        private int _cloneDepth, _nextVirtualLayer, _virtualLayerBase, _maxMappedPhysLayer;
        private Queue<Action>? _deferredCalls;

        private struct DynamicScopeState
        {
            public object? InnateAnimatorKey;
            public Func<int, int>? PhysicalToVirtualLayerMapper;
        }

        private DynamicScopeState _curDynScope = new();

        /// <summary>
        ///     When cloning an innate animator, this property will be set to the key of the animator.
        ///     In the case of VRChat, this contains the layer type while cloning.
        /// </summary>
        public object? ActiveInnateLayerKey => _curDynScope.InnateAnimatorKey;

        public CloneContext(IPlatformAnimatorBindings platformBindings)
        {
            PlatformBindings = platformBindings;
            _nextVirtualLayer = _virtualLayerBase = 0x10_0000;
        }

        private class DynamicScope : IDisposable
        {
            private readonly CloneContext _context;
            private readonly DynamicScopeState _priorStack;

            public DynamicScope(CloneContext context)
            {
                _context = context;
                _priorStack = context._curDynScope;
            }

            public void Dispose()
            {
                _context._curDynScope = _priorStack;
            }
        }

        private class DistinctScope : IDisposable
        {
            private readonly CloneContext _context;
            private readonly Dictionary<object, object> _priorClones;
            private readonly Queue<Action>? _priorDeferredCalls;

            public DistinctScope(CloneContext context)
            {
                _context = context;
                _priorClones = context._clones;
                _priorDeferredCalls = context._deferredCalls;
            }

            public void Dispose()
            {
                try
                {
                    _context.FlushDeferredCalls();
                }
                finally
                {
                    _context._clones = _priorClones;
                    _context._deferredCalls = _priorDeferredCalls;
                }
            }
        }

        internal IDisposable PushActiveInnateKey(object? key)
        {
            var scope = new DynamicScope(this);

            _curDynScope.InnateAnimatorKey = key;

            return scope;
        }

        /// <summary>
        ///     Opens a new scope, within which any cloned objects will get a new clone (instead of reusing previously
        ///     cloned virtual objects). Disposing the scope finishes its deferred clones before restoring the prior cache.
        ///     The main use case of this is where you might want to merge the same animator controller multiple times.
        /// </summary>
        /// <returns></returns>
        internal IDisposable PushDistinctScope()
        {
            var scope = new DistinctScope(this);
            _clones = new Dictionary<object, object>();
            _deferredCalls = null; // Leave any pending outer work with its own clone cache.

            return scope;
        }

        /// <summary>
        ///     Resolves AnimatorOverrideController mappings for the given clip.
        ///     This method no longer performs any mapping (mappings are applied after cloning completes) and always
        ///     returns the original clip.
        /// </summary>
        [Obsolete(
            "This method never returned a non-identity mapping from externally-facing extension surfaces; it has no purpose and should not be used.")]
        public AnimationClip MapClipOnClone(AnimationClip clip)
        {
            return clip;
        }

        internal bool TryGetValue<T, U>(T key, out U? value)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            
            var rv = _clones.TryGetValue(key, out var tmp);

            if (rv) value = (U?)tmp;
            else value = default;

            return rv;
        }

        [return: NotNullIfNotNull("key")]
        internal U? GetOrClone<T, U>(T? key, Func<CloneContext, T, U> clone) where U : class
        {
            try
            {
                _cloneDepth++;

                if (key == null || (key is Object obj && obj == null)) return null;
                if (TryGetValue(key, out U? value)) return value!;
                value = clone(this, key);
                _clones[key] = value;

                if (value is VirtualNode node && node.OriginalObjectExposed is { } unityObj)
                {
                    NodeToReference[node] = ObjectRegistry.GetReference(unityObj);
                }
                
                return value;
            }
            finally
            {
                if (--_cloneDepth == 0) FlushDeferredCalls();
            }
        }

        /// <summary>
        ///     Runs deferred clone actions in the current scope, including any they spawn.
        /// </summary>
        private void FlushDeferredCalls()
        {
            var deferredCalls = _deferredCalls;
            if (deferredCalls == null || deferredCalls.Count == 0) return;

            // Note that deferred actions might spawn other clones, so be careful not to recurse while flushing.
            _cloneDepth++;

            try
            {
                while (deferredCalls.TryDequeue(out var action)) action();
            }
            finally
            {
                _cloneDepth--;
            }
        }

        internal int AllocateVirtualLayerSpace(int n)
        {
            var layerStart = _nextVirtualLayer;
            _nextVirtualLayer += n;
            _virtualLayerBase = layerStart;
            _maxMappedPhysLayer = n;

            return layerStart;
        }

        internal int AllocateSingleVirtualLayer()
        {
            return _nextVirtualLayer++;
        }

        internal StateMachineBehaviour ImportBehaviour(StateMachineBehaviour behaviour)
        {
            // Object.Instantiate is surprisingly slow for these objects; CreateInstance + CopySerialized is much faster.
            var newBehaviour = (StateMachineBehaviour)ScriptableObject.CreateInstance(behaviour.GetType());
            EditorUtility.CopySerialized(behaviour, newBehaviour);
            newBehaviour.name = behaviour.name;
            PlatformBindings.VirtualizeStateBehaviour(this, newBehaviour);
            return newBehaviour;
        }

        [return: NotNullIfNotNull("controller")]
        public VirtualAnimatorController? Clone(RuntimeAnimatorController? controller)
        {
            using var _ = new ProfilerScope("Clone Animator Controller", controller);
            return GetOrClone(controller, VirtualAnimatorController.Clone);
        }

        /// <summary>
        ///     Clones an animator controller, without reusing any objects from prior clones.
        /// </summary>
        /// <param name="controller"></param>
        /// <param name="layerKey"></param>
        /// <returns></returns>
        [return: NotNullIfNotNull("controller")]
        public VirtualAnimatorController? CloneDistinct(RuntimeAnimatorController? controller, object? layerKey = null)
        {
            using var _ = PushDistinctScope();
            return layerKey != null ? Clone(controller, layerKey) : Clone(controller);
        }

        [return: NotNullIfNotNull("controller")]
        public VirtualAnimatorController? Clone(RuntimeAnimatorController? controller, object layerKey)
        {
            using var _ = PushActiveInnateKey(layerKey);

            return Clone(controller);
        }

        [return: NotNullIfNotNull("layer")]
        public VirtualLayer? Clone(AnimatorControllerLayer? layer, int index)
        {
            using var _ = new ProfilerScope("Clone Animator Layer");
            return GetOrClone(layer, (ctx, obj) => VirtualLayer.Clone(ctx, obj, index));
        }

        [return: NotNullIfNotNull("stateMachine")]
        public VirtualStateMachine? Clone(AnimatorStateMachine? stateMachine)
        {
            using var _ = new ProfilerScope("Clone State Machine", stateMachine);
            return GetOrClone(stateMachine, VirtualStateMachine.Clone);
        }

        [return: NotNullIfNotNull("transition")]
        public VirtualStateTransition? Clone(AnimatorStateTransition? transition)
        {
            using var _ = new ProfilerScope("Clone State Transition", transition);
            return GetOrClone(transition, VirtualStateTransition.Clone);
        }

        [return: NotNullIfNotNull("transition")]
        public VirtualTransition? Clone(AnimatorTransition? transition)
        {
            using var _ = new ProfilerScope("Clone Transition", transition);
            return GetOrClone(transition, VirtualTransition.Clone);
        }

        [return: NotNullIfNotNull("state")]
        public VirtualState? Clone(AnimatorState? state)
        {
            using var _ = new ProfilerScope("Clone State", state);
            return GetOrClone(state, VirtualState.Clone);
        }

        [return: NotNullIfNotNull("m")]
        public VirtualMotion? Clone(Motion? m)
        {
            using var _ = new ProfilerScope("Clone Motion", m);
            return GetOrClone(m, VirtualMotion.Clone);
        }

        [return: NotNullIfNotNull("clip")]
        public VirtualClip? Clone(AnimationClip? clip)
        {
            using var _ = new ProfilerScope("Clone Clip", clip);
            return GetOrClone(clip, VirtualClip.Clone);
        }

        public VirtualAvatarMask? Clone(AvatarMask layerAvatarMask)
        {
            using var _ = new ProfilerScope("Clone Avatar Mask", layerAvatarMask);
            return GetOrClone(layerAvatarMask, VirtualAvatarMask.Clone);
        }
        
        public void DeferCall(Action action)
        {
            var overrideStack = _curDynScope;
            // Preserve ambient dynamic-scope state (innate animator key, layer mapper) when we defer calls
            if (_cloneDepth > 0)
                (_deferredCalls ??= new Queue<Action>()).Enqueue(() =>
                {
                    using var _ = new DynamicScope(this);
                    _curDynScope = overrideStack;

                    action();
                });
            else action();
        }

        public int CloneSourceToVirtualLayerIndex(int layerIndex)
        {
            if (_curDynScope.PhysicalToVirtualLayerMapper != null)
            {
                return _curDynScope.PhysicalToVirtualLayerMapper(layerIndex);
            }
            
            return layerIndex < _maxMappedPhysLayer && layerIndex >= 0
                ? layerIndex + _virtualLayerBase
                : -1;
        }
        
        internal IDisposable PushPhysicalToVirtualLayerMapper(Func<int, int> mapper)
        {
            var scope = new DynamicScope(this);
            _curDynScope.PhysicalToVirtualLayerMapper = mapper;
            return scope;
        }

    }
}