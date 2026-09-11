using System;
using System.Threading;
using GameMain;
using NUnit.Framework;
using UnityEngine;

namespace Project.Test
{
    public class EyeTrackingValidationRenderQualityTests
    {
        private EyeTrackingValidationRenderQualityScope m_Scope;

        [TearDown]
        public void Cleanup()
        {
            m_Scope?.Dispose();
            m_Scope = null;
            Assert.IsFalse(EyeTrackingValidationRenderQualityScope.IsActive);
        }

        [Test]
        public void AssessmentUsesFullResolutionAndRestoresEveryOriginalValue()
        {
            var settings = new FakeSettings();
            m_Scope = EyeTrackingValidationRenderQualityScope.Begin(settings);
            Assert.IsTrue(EyeTrackingValidationRenderQualityScope.IsActive);
            Assert.IsFalse(settings.DynamicResolution);
            Assert.IsFalse(settings.DynamicFoveation);
            Assert.IsFalse(settings.EyeTrackedFoveation);
            Assert.AreEqual(0, settings.FoveationLevel);
            Assert.AreEqual(1f, settings.EyeTextureScale);
            Assert.AreEqual(1f, settings.ViewportScale);
            Assert.AreEqual(Vector2.one, settings.ScalableBufferScale);
            Assert.AreEqual(1f, settings.PipelineRenderScale);
            m_Scope.Dispose();
            AssertRestored(settings);
        }

        [Test]
        public void DuplicateDisposeDoesNotWriteOrResumeTwice()
        {
            var settings = new FakeSettings();
            m_Scope = EyeTrackingValidationRenderQualityScope.Begin(settings);
            m_Scope.Dispose();
            int writes = settings.Writes;
            m_Scope.Dispose();
            Assert.AreEqual(writes, settings.Writes);
            AssertRestored(settings);
        }

        [Test]
        public void FailedSnapshotDoesNotWriteAnySettings()
        {
            var settings = new FakeSettings { ThrowOnFoveationRead = true };
            Assert.Throws<InvalidOperationException>(() => EyeTrackingValidationRenderQualityScope.Begin(settings));
            Assert.AreEqual(0, settings.Writes);
            Assert.IsFalse(EyeTrackingValidationRenderQualityScope.IsActive);
            settings.ThrowOnFoveationRead = false;
            AssertRestored(settings);
        }

        [Test]
        public void FailedBeginRestoresEvenTheSetterThatThrewAfterWriting()
        {
            var settings = new FakeSettings { ThrowAfterNextWrite = nameof(FakeSettings.ScalableBufferScale) };
            Assert.Throws<InvalidOperationException>(() => EyeTrackingValidationRenderQualityScope.Begin(settings));
            AssertRestored(settings);
            Assert.IsFalse(EyeTrackingValidationRenderQualityScope.IsActive);
            // A rejected task must not strand the next task's bootstrap lock.
            m_Scope = EyeTrackingValidationRenderQualityScope.Begin(settings);
            Assert.IsTrue(EyeTrackingValidationRenderQualityScope.IsActive);
        }

        [Test]
        public void SingleRestoreFailureStillRestoresOthersAndReleasesOwnership()
        {
            var settings = new FakeSettings();
            m_Scope = EyeTrackingValidationRenderQualityScope.Begin(settings);
            settings.ThrowAfterNextWrite = nameof(FakeSettings.PipelineRenderScale);
            Assert.Throws<AggregateException>(() => m_Scope.Dispose());
            AssertRestored(settings);
            Assert.IsFalse(EyeTrackingValidationRenderQualityScope.IsActive);
            int writes = settings.Writes;
            m_Scope.Dispose();
            Assert.AreEqual(writes, settings.Writes);
        }

        [Test]
        public void NestedScopeCannotOverwriteOriginalSnapshot()
        {
            var settings = new FakeSettings();
            m_Scope = EyeTrackingValidationRenderQualityScope.Begin(settings);
            var other = new FakeSettings();
            Assert.Throws<InvalidOperationException>(() => EyeTrackingValidationRenderQualityScope.Begin(other));
            Assert.AreEqual(0, other.Writes);
            Assert.IsTrue(EyeTrackingValidationRenderQualityScope.IsActive);
            m_Scope.Dispose();
            AssertRestored(settings);
        }

        [Test]
        public void BackgroundThreadCannotMutateRenderStateOrReleaseOwnership()
        {
            var settings = new FakeSettings();
            m_Scope = EyeTrackingValidationRenderQualityScope.Begin(settings);
            int writes = settings.Writes;
            Exception failure = null;
            var worker = new Thread(() => { try { m_Scope.Dispose(); } catch (Exception e) { failure = e; } });
            worker.Start();
            Assert.IsTrue(worker.Join(5000));
            Assert.IsInstanceOf<InvalidOperationException>(failure);
            Assert.AreEqual(writes, settings.Writes);
            Assert.IsTrue(EyeTrackingValidationRenderQualityScope.IsActive);
            m_Scope.Dispose();
            AssertRestored(settings);
        }

        private static void AssertRestored(FakeSettings settings)
        {
            Assert.IsTrue(settings.DynamicResolution);
            Assert.IsTrue(settings.DynamicFoveation);
            Assert.IsTrue(settings.EyeTrackedFoveation);
            Assert.AreEqual(3, settings.FoveationLevel);
            Assert.AreEqual(1.2f, settings.EyeTextureScale);
            Assert.AreEqual(0.76f, settings.ViewportScale);
            Assert.AreEqual(new Vector2(0.77f, 0.78f), settings.ScalableBufferScale);
            Assert.AreEqual(0.85f, settings.PipelineRenderScale);
        }

        private sealed class FakeSettings : EyeTrackingValidationRenderQualityScope.ISettings
        {
            public int Writes;
            public string ThrowAfterNextWrite;
            public bool ThrowOnFoveationRead;
            private bool m_DynamicResolution = true, m_DynamicFoveation = true, m_EyeTrackedFoveation = true;
            private float m_EyeTextureScale = 1.2f, m_ViewportScale = 0.76f;
            private float? m_PipelineRenderScale = 0.85f;
            private Vector2 m_ScalableBufferScale = new Vector2(0.77f, 0.78f);
            private int m_FoveationLevel = 3;
            private void Written(string property)
            {
                Writes++;
                if (ThrowAfterNextWrite != property) return;
                ThrowAfterNextWrite = null;
                throw new InvalidOperationException("Injected setter failure: " + property);
            }
            public bool DynamicResolution { get => m_DynamicResolution; set { m_DynamicResolution = value; Written(nameof(DynamicResolution)); } }
            public bool DynamicFoveation { get => m_DynamicFoveation; set { m_DynamicFoveation = value; Written(nameof(DynamicFoveation)); } }
            public bool EyeTrackedFoveation { get => m_EyeTrackedFoveation; set { m_EyeTrackedFoveation = value; Written(nameof(EyeTrackedFoveation)); } }
            public float EyeTextureScale { get => m_EyeTextureScale; set { m_EyeTextureScale = value; Written(nameof(EyeTextureScale)); } }
            public float ViewportScale { get => m_ViewportScale; set { m_ViewportScale = value; Written(nameof(ViewportScale)); } }
            public Vector2 ScalableBufferScale { get => m_ScalableBufferScale; set { m_ScalableBufferScale = value; Written(nameof(ScalableBufferScale)); } }
            public float? PipelineRenderScale { get => m_PipelineRenderScale; set { m_PipelineRenderScale = value; Written(nameof(PipelineRenderScale)); } }
            public int FoveationLevel
            {
                get { if (ThrowOnFoveationRead) throw new InvalidOperationException("Injected snapshot failure"); return m_FoveationLevel; }
                set { m_FoveationLevel = value; Written(nameof(FoveationLevel)); }
            }
        }
    }
}
