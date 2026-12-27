import { useNavigate, useParams, useSearchParams } from "react-router-dom";
import { GuestMeetPage } from "../guest/GuestMeetPage";

/** A town hall's external presenter, from their own link (T-864): straight to the devices, then in. A town hall has no page of its own to show first. */
export function PresenterJoin() {
  const { code = "" } = useParams();
  const [search] = useSearchParams();
  const navigate = useNavigate();
  return <GuestMeetPage webinarToken={search.get("t") ?? ""} onSignIn={() => navigate(`/meet/${code}`)} />;
}
