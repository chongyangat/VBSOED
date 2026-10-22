#if MANAGER_SERVER
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace GameLogic
{
    /// <summary>
    /// Keeps the operator's selected uGUI panel above sibling panels for both
    /// drawing and raycasts. Only user interaction/explicit expansion changes order.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ManagerOperatorPanelFocus : MonoBehaviour, IPointerDownHandler, ISelectHandler
    {
        private Transform m_PanelRoot;

        public static void Bind(GameObject panelRoot)
        {
            if (panelRoot == null) return;
            BindControl(panelRoot, panelRoot.transform);
            // Pointer events handled by a Button/InputField do not bubble to the
            // background. Listen on the same object without consuming the event.
            foreach (Selectable control in panelRoot.GetComponentsInChildren<Selectable>(true))
                BindControl(control.gameObject, panelRoot.transform);
        }

        private static void BindControl(GameObject control, Transform panelRoot)
        {
            ManagerOperatorPanelFocus focus = control.GetComponent<ManagerOperatorPanelFocus>();
            if (focus == null) focus = control.AddComponent<ManagerOperatorPanelFocus>();
            focus.m_PanelRoot = panelRoot;
        }

        public static void BringToFront(GameObject panelRoot)
        {
            if (panelRoot != null && panelRoot.activeInHierarchy)
                panelRoot.transform.SetAsLastSibling();
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (m_PanelRoot != null) BringToFront(m_PanelRoot.gameObject);
        }

        public void OnSelect(BaseEventData eventData)
        {
            if (m_PanelRoot != null) BringToFront(m_PanelRoot.gameObject);
        }
    }
}
#endif
