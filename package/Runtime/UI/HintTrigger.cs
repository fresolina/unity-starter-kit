using UnityEngine;
using UnityEngine.EventSystems;

namespace Lotec.StarterKit {
    /// <summary>Shows a setting's tooltip in the <see cref="SettingsMenu"/> while its control is hovered or selected.</summary>
    [AddComponentMenu("")]
    class HintTrigger : MonoBehaviour, IPointerEnterHandler, ISelectHandler {
        SettingsMenu _menu;
        Setting _setting;

        public void Init(SettingsMenu menu, Setting setting) {
            _menu = menu;
            _setting = setting;
        }

        public void OnPointerEnter(PointerEventData eventData) => _menu.ShowHint(_setting);
        public void OnSelect(BaseEventData eventData) => _menu.ShowHint(_setting);
    }
}
