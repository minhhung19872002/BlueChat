import { useRef, useState, type DragEvent } from "react";

/**
 * Files dropped anywhere on a compose box become attachments (T-443), and the box shows it is ready to take them while files are dragged
 * over it (T-444); text drags are left to the editor. `attach` undefined turns it off.
 */
export function useFileDrop<T extends HTMLElement>(attach?: (files: File[]) => void) {
  const [over, setOver] = useState(false);
  // Enter and leave fire for every child crossed; the count says when the pointer has really left the box.
  const depth = useRef(0);
  const carriesFiles = (event: DragEvent<T>) => Array.from(event.dataTransfer?.types ?? []).includes("Files");
  if (!attach) return { over: false, props: {} };
  return {
    over,
    props: {
      onDragEnter: (event: DragEvent<T>) => { if (!carriesFiles(event)) return; depth.current += 1; setOver(true); },
      onDragLeave: (event: DragEvent<T>) => {
        if (!carriesFiles(event)) return;
        depth.current = Math.max(0, depth.current - 1);
        if (depth.current === 0) setOver(false);
      },
      onDragOver: (event: DragEvent<T>) => { if (carriesFiles(event)) event.preventDefault(); },
      onDrop: (event: DragEvent<T>) => {
        depth.current = 0;
        setOver(false);
        if (!event.dataTransfer || event.dataTransfer.files.length === 0) return;
        event.preventDefault();
        attach(Array.from(event.dataTransfer.files));
      },
    },
  };
}
