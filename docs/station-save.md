# Save the current station

For snapshots to a new test file, Save As, project inventory and opening a saved
test station, see [station lifecycle](station-lifecycle.md). Those are separate
operations. All POST routes use the [persistent job protocol](jobs.md).

`POST /api/station/save` persists the active station model to its existing `.rsstn`
file using public ABB `Project.Save()`. This is a disk write, not an Undo step.
It does not save/export controller RAPID or create a controller backup.

Request: application/json, 1–4096 bytes; both strings required, unknown/duplicate
fields and nulls rejected. Read both values from fresh `GET /api/status`:

```json
{"stationId":"<status.stationId>","expectedStationFile":"<status.stationFile>"}
```

stationId is at most 128 characters; expectedStationFile is at most 1024. The path
must match the station's existing full path, case-insensitively, without path
normalization. It is an expected-value precondition, not a destination path.
Save As, initial save, creating missing files, arbitrary destinations and protected
ST_Palletizing_80 station names/files are unsupported. File must exist and be
writable. Simulator must be Init, Ready or Stopped. Every station controller must
be observable through PC SDK with RAPID Stopped; no motor-state change is made.
No controller means that this controller precondition is vacuously satisfied.

Supply `X-RobotStudio-Request-Id`. Admission returns 202; a done job has result
`{stationId,stationFile,saved:true,stationDirty:false,wasDirty,controllerDataSaved:false}`.
The handler calls Save only when dirty and checks the resulting station state and
file existence. No full reopen/content verification is implied. A clean station
returns success with wasDirty=false and performs no Save call. Other open projects
and their unsaved data are not included.

Invalid body/media type/size or missing request ID gives HTTP 400. Station,
file, simulator and controller precondition conflicts fail the admitted job.
Authentication/method/queue/journal admission errors, persistent replay, recovery
and read-only reconciliation follow [jobs.md](jobs.md). A save cannot be rolled
back. An identical request ID never saves intervening edits a second time; saving
new edits requires a new operation ID after checking the intended station/path.
There is no file-version concurrency check against manual edits.
