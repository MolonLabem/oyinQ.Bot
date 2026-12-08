import { useEffect, useRef } from "react";
import { useBackButton } from "./useBackButton";

// Shared native-dialog lifecycle: keep the sheet above the keyboard and restore
// the underlying screen's scroll, focus and Telegram Back handler on dismissal.
export function useMobileDialog(onClose: () => void) {
  const dialog = useRef<HTMLDialogElement>(null);
  useBackButton(true, onClose, true);
  useEffect(() => {
    const node = dialog.current!;
    const opener = document.activeElement as HTMLElement | null;
    const scroll = window.scrollY;
    const previous = { position: document.body.style.position, top: document.body.style.top, width: document.body.style.width };
    document.body.style.position = "fixed"; document.body.style.top = `-${scroll}px`; document.body.style.width = "100%";
    node.showModal();
    return () => {
      node.close(); Object.assign(document.body.style, previous); window.scrollTo(0, scroll); opener?.focus({ preventScroll: true });
    };
  }, []);
  return dialog;
}
