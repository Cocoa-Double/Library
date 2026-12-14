using UnityEditor;
using UnityEngine;

using Cocoa.Lib.Desktop;
using Cocoa.Lib.SpriteAnimation;

namespace Cocoa.Lib.Editor.Desktop
{
    /// <summary>
    /// 데스크톱 펫 기본 구성을 한 번에 만듭니다. 모든 변경은 실행 취소 한 번으로 되돌릴 수 있습니다.
    /// </summary>
    /// <remarks>
    /// DesktopWindow 오브젝트를 만들고, 카메라(이미 지정된 카메라가 있으면 그것, 없으면 메인 카메라)를 투명 배경(알파 0 Solid Color)·HDR 끔으로 맞추고, 원근 카메라면 직교로 바꿀지 묻고,
    /// 원하면 SpriteSheetAnimator 와 DesktopDragHandle 이 붙은 캐릭터 자리 표시자를 만들어 Overlay 끌기 대상으로 연결합니다.
    /// </remarks>
    internal static class DesktopPetSetupMenu
    {
        private const string MenuPath = "GameObject/Cocoa/Lib/Desktop Pet Setup";

        [MenuItem(MenuPath, false, 10)]
        private static void Setup()
        {
            DesktopWindow existing = Object.FindFirstObjectByType<DesktopWindow>(FindObjectsInactive.Include);
            if (existing != null && !EditorUtility.DisplayDialog("Desktop Pet Setup", $"이미 DesktopWindow('{existing.name}')가 있습니다. 카메라 설정만 다시 맞출까요?", "카메라만 맞추기", "취소"))
            {
                Selection.activeObject = existing;
                return;
            }

            bool createCharacter = existing == null && EditorUtility.DisplayDialog("Desktop Pet Setup", "SpriteSheetAnimator 캐릭터 자리 표시자도 만들까요?\n(시트는 나중에 인스펙터에서 지정합니다)", "만들기", "건너뛰기");

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Desktop Pet Setup");

            DesktopWindow window = existing;
            if (window == null)
            {
                GameObject windowObject = new GameObject("DesktopWindow");
                Undo.RegisterCreatedObjectUndo(windowObject, "Desktop Pet Setup");
                window = Undo.AddComponent<DesktopWindow>(windowObject);
            }

            SerializedObject serialized = new SerializedObject(window);
            SerializedProperty cameraProperty = serialized.FindProperty("_camera");

            //== 이미 지정한 카메라가 있으면 그 카메라를 맞추고 참조는 바꾸지 않습니다.
            Camera assigned = cameraProperty.objectReferenceValue as Camera;
            Camera camera = SetupCamera(assigned);
            if (assigned == null)
            {
                cameraProperty.objectReferenceValue = camera;
            }

            if (createCharacter)
            {
                GameObject character = new GameObject("Character");
                Undo.RegisterCreatedObjectUndo(character, "Desktop Pet Setup");

                //== SpriteSheetAnimator 는 SpriteRenderer 를 요구하므로 함께 붙습니다.
                Undo.AddComponent<SpriteSheetAnimator>(character);
                Undo.AddComponent<DesktopDragHandle>(character);
                SerializedProperty targetProperty = serialized.FindProperty("_overlayDragTarget");
                if (targetProperty.objectReferenceValue == null)
                {
                    targetProperty.objectReferenceValue = character.transform;
                }

                Selection.activeGameObject = character;
            }
            else
            {
                Selection.activeObject = window;
            }

            serialized.ApplyModifiedProperties();
            Undo.CollapseUndoOperations(group);

            if (DesktopProjectChecker.Collect().Count > 0)
            {
                DesktopProjectCheckerWindow.Open();
            }
        }

        private static Camera SetupCamera(Camera assigned)
        {
            Camera camera = assigned != null ? assigned : Camera.main;
            if (camera == null)
            {
                GameObject cameraObject = new GameObject("Main Camera") { tag = "MainCamera" };
                Undo.RegisterCreatedObjectUndo(cameraObject, "Desktop Pet Setup");
                cameraObject.transform.position = new Vector3(0f, 0f, -10f);
                camera = Undo.AddComponent<Camera>(cameraObject);
            }

            Undo.RecordObject(camera, "Desktop Pet Setup");
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
            camera.allowHDR = false;

            //== 원근 카메라를 쓰는 3D 펫도 있으므로 직교로 바꾸기 전에 묻습니다.
            if (!camera.orthographic && EditorUtility.DisplayDialog("Desktop Pet Setup", $"카메라 '{camera.name}' 가 원근(Perspective) 카메라입니다. 2D 펫에 맞게 직교(Orthographic)로 바꿀까요?\n(3D 캐릭터라면 그대로 두세요)", "직교로 바꾸기", "그대로 두기"))
            {
                camera.orthographic = true;
            }

            return camera;
        }
    }
}
