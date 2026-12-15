import { useParams, useSearchParams } from "react-router-dom";
import { webinarsApi } from "../../api/webinars";
import RecordingPage from "../recordings/RecordingPage";

/** A webinar's published recording, opened with a registrant's own link (T-654): account or not. */
export function WebinarRecording() {
  const { code = "" } = useParams();
  const [search] = useSearchParams();
  const token = search.get("t") ?? "";
  return <RecordingPage source={{ key: `webinar:${code}:${token}`, url: webinarsApi.recordingUrl(code, token),
    fileUrl: (file) => webinarsApi.recordingFileUrl(code, token, file) }} />;
}
