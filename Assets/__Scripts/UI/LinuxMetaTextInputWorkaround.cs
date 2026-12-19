using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal static class LinuxMetaTextInputWorkaround
{
#if UNITY_STANDALONE_LINUX && !UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize() => Install(new Harmony("com.caeden117.chromapper.linuxmetatextinput"));
#endif

    internal static void Install(Harmony harmony)
    {
        var prefix = new HarmonyMethod(typeof(LinuxMetaTextInputWorkaround), nameof(ClearLeakedMetaCharacter));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(TMP_InputField), "KeyPressed"), prefix: prefix);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(InputField), "KeyPressed"), prefix: prefix);
    }

    private static void ClearLeakedMetaCharacter(Event evt)
    {
        // Linux can report a Meta key code as a typed character, even in a character-only event.
        var character = evt.character;
        if (character == (char)KeyCode.LeftMeta || character == (char)KeyCode.RightMeta)
            evt.character = '\0';
    }
}
