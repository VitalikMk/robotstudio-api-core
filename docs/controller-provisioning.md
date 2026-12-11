# Controller provisioning boundary

Automated From Layout creation is not implemented. Inspection of the installed
RobotStudio 2026.3 SDK and ABB's published API reference did not establish a
supported public operation that creates a controller system from a selected
RobotWare package and a station robot. This is a capability gap, not an assertion
that ABB can never offer such an interface.

The public [VirtualController API](https://developercenter.robotstudio.com/api/robotstudio/api/ABB.Robotics.RobotStudio.Stations.VirtualController.html)
has a constructor taking an **existing system directory**, read-only
`SystemState` and `MappingState`, and `StartAsync` overloads that can accept
mechanisms to map. These do not create a RobotWare system from layout. The
[SDK assembly list](https://developercenter.robotstudio.com/api/robotstudio/articles/Introduction/Installation.html)
identifies the documented RobotStudio SDK surface. CLR-public symbols in
internal RobotStudio namespaces or installed `SystemBuilder` and
`InstallationEditorSDK` binaries are insufficient evidence of a supported
external provisioning interface. No dependency on these binaries, reflection
invocation, internal service or wizard automation is added to the API.

## Discovery before planning a build

`GET /api/status` exposes `controllerProvisioningVersion: 0` and
`controllerProvisioningState: "UnavailableNoSupportedSystemCreation"`, including
when no station is open. Version 0 means this API cannot create an independent
controller system. The state describes this implementation's capability gap,
not an ABB-wide impossibility or a missing RobotWare package. An older add-in
that omits these fields has unknown provisioning capability; clients must not
interpret absence as support. Neither installing RobotWare nor opening a station
changes this capability. There is no controller-creation or add-existing-system
POST route, and the station builder does not create, copy, register or start VC
systems. Clients must stop a plan requiring independent provisioning before any
build POST, retaining that unmet prerequisite for the caller.

`GET /api/library/robotware` lists installed package candidates, not compatibility
or controller creation. `GET /api/controllers` reports existing station controller
identity, mapping state and unit object IDs; `/api/controllers/state` separately
observes RAPID/motors. See the [inventory contract](tools-and-controller-state.md#get-apicontrollers).
Controller and robot presence alone do not prove a valid mapping or stopped RAPID.

A future prepared-system workflow must identify a trusted, already-created system
by its system GUID and directory before registration. A station `controllerId`
identifies the station wrapper; it is not that system GUID. Distinct station files
or wrapper IDs do not establish independent controller systems. Matching nonempty
system GUIDs or matching directory paths indicate shared identity/references and
must be investigated before any clone or startup. Different values alone also do
not prove independence: system dependencies, copying semantics and final native
identity still need verification. No directory-copy workaround is implemented.

## Investigation scope

The December 11 source-only review reconfirmed the documented constructor and
startup boundary against the public reference and installed RobotStudio 2026.3
SDK. The installation also contains `RobInstallManagerAPI.dll` and Installation
Manager Python services. These are implementation artifacts, not established
external provisioning contracts. They were not invoked or added as dependencies.
No controller system was created, copied, registered or started during this work.
The new status/inventory fields require separate native read-only acceptance;
earlier station-builder acceptance does not cover them.

## Implementation prerequisites

A future creation implementation needs ABB's supported provisioning interface
and RobotWare-family/version constraints first. Its contract must distinguish
system creation, controller startup and mechanism mapping; bound readiness waits;
expose partial results and uncertain outcomes; verify the selected robot/task
mapping; and require an agreed startup/stop scenario. A visible From Layout
wizard does not meet those requirements. Station copying also does not provision
or duplicate the controller systems referenced by the station.
