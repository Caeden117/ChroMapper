using NUnit.Framework;
using UnityEngine;

namespace Tests.Editor
{
    public class MirrorMaskGenerationTest
    {
        [TestCase(true)]
        [TestCase(false)]
        public void RuntimeExportMaskRestoresStartupActivationOnlyWhenEnabled(bool isEnabled)
        {
            var runway = new GameObject("Test runway");
            runway.SetActive(false);
            runway.AddComponent<PlanarReflection>();
            var mask = new GameObject("Test mask");
            try
            {
                mask.SetActive(false);
                var data = new DisableWhenMirrorIsEnabledData
                {
                    IsEnabled = isEnabled,
                    MirrorObjectId = "TestMirror"
                };
                var container = new CreateContainer();
                container.ChromaIdObjects.Add(data.MirrorObjectId, runway);
                data.SpawnComponent(mask);
                data.Apply(container);
                var controller = data.GetComponent();
                Assert.That(controller.Mirror, Is.SameAs(runway.GetComponent<PlanarReflection>()));
                Assert.That(controller.enabled, Is.EqualTo(isEnabled));
                Assert.That(mask.activeSelf, Is.EqualTo(isEnabled));
            }
            finally
            {
                Object.DestroyImmediate(mask);
                Object.DestroyImmediate(runway);
            }
        }
    }
}
