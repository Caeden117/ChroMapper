using System;
using Newtonsoft.Json;
using UnityEngine;

public class LightSwitchEventEffectData
{
    public EnvironmentEventType EventType;
    public float OffColorIntensity;
    public bool LightOnStart;
    public int LightsId;

    public FixedColorsData FixedColors;

    public sealed class FixedColorsData
    {
        [JsonProperty(Required = Required.Always)] public Color LightColor0;
        [JsonProperty(Required = Required.Always)] public Color LightColor1;
        [JsonProperty(Required = Required.Always)] public Color HighlightColor0;
        [JsonProperty(Required = Required.Always)] public Color HighlightColor1;
        [JsonProperty(Required = Required.Always)] public Color LightColor0Boost;
        [JsonProperty(Required = Required.Always)] public Color LightColor1Boost;
        [JsonProperty(Required = Required.Always)] public Color HighlightColor0Boost;
        [JsonProperty(Required = Required.Always)] public Color HighlightColor1Boost;

        public Color[] ToArray() => new[]
        {
            LightColor0, LightColor1, HighlightColor0, HighlightColor1,
            LightColor0Boost, LightColor1Boost, HighlightColor0Boost, HighlightColor1Boost
        };
    }

    public void FillComponents(GameObject self, BasicLightEffect comp, CreateContainer container)
    {
        comp.OffIntensity = OffColorIntensity;
        comp.LightOnStart = LightOnStart;
        comp.FixedColors = FixedColors?.ToArray() ?? Array.Empty<Color>();
    }
}
