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

`GET /api/library/robotware` lists installed package candidates, not compatibility
or controller creation. `GET /api/controllers` reports mapping state and unit
object IDs; `/api/controllers/state` observes RAPID/motors of existing controllers.

A future creation implementation needs ABB's supported provisioning interface
and RobotWare-family/version constraints first. Its contract must distinguish
system creation, controller startup and mechanism mapping; bound readiness waits;
expose partial results and uncertain outcomes; verify the selected robot/task
mapping; and require an agreed startup/stop scenario. A visible From Layout
wizard does not meet those requirements. Station copying also does not provision
or duplicate the controller systems referenced by the station.
