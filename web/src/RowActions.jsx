// Per-row actions for one Download. Rendered in the "Actions" column of the Download List.
//
// Slots for later tickets (add buttons here; call api() from ./api.js, then onChanged()):
//   06: Pause (Downloading/Waiting), Resume (Paused), Retry (Failed)
//   07: Delete with "also delete file" checkbox (any state), Open folder (Done)
//
// `onChanged` re-polls the list right away so the row updates without waiting a second.

export default function RowActions({ download, onChanged }) {
  return <div className="row-actions" />
}
