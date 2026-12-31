import { forwardRef, useState, type ComponentProps } from "react";
import { MarkdownEditor, useComposeMode } from "./MarkdownEditor";
import { RichEditor, type RichEditorHandle } from "./RichEditor";

/**
 * The box a message is written in, in the person's compose mode: formatted, or Markdown (T-852, T-1048). The mode is one for every chat and
 * channel; switching it carries on with `html`, what is written so far.
 */
export const MessageEditor = forwardRef<RichEditorHandle, ComponentProps<typeof RichEditor> & { html: string }>(
  function MessageEditor({ html, initialHtml = "", ...props }, ref) {
    const [mode] = useComposeMode();
    const [start, setStart] = useState({ mode, html: initialHtml });
    if (start.mode !== mode) setStart({ mode, html });
    if (mode === "rich") return <RichEditor {...props} ref={ref} initialHtml={start.html} />;
    const { label, placeholder, disabled, autoFocus, mentionItems, onChange, onSubmit, onFiles } = props;
    return <MarkdownEditor {...{ label, placeholder, disabled, autoFocus, mentionItems, onChange, onSubmit, onFiles }} ref={ref} initialHtml={start.html} />;
  });
