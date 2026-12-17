# Conectify

Conectify is a home automation system I build and run in my own house. It brings sensors and switches into one place, whether they are boards I made myself on ESP32 or devices you can buy, like Shelly relays, Zigbee sensors or SmartThings. In that one place you can see them, control them and let them react to each other. Everything runs on a single server at home.

Current version: 2.0.0

## Overview

Smart home devices usually work well on their own, but every brand comes with its own app, its own cloud account and its own idea of what an automation is. After a few years you have five apps on the phone and nothing that knows what is going on in the whole house.

Conectify sits above all of that. Whatever a device is, it shows up as a set of sensors and actuators. A sensor reports something: a temperature, whether a window is open, how much power the washing machine draws. An actuator is something you can control: a light, a socket, a blind. Once a device is connected, it looks and behaves like everything else in the system, no matter who made it.

You use Conectify through a web app that works on a phone as well as on a computer. On Android you can also put selected values and switches on the home screen as widgets. All data stays in your own database at home. When the internet goes down, everything keeps working except the parts that need the internet by nature, like the weather forecast.

## Highlights

- **Everything in one place.** All sensors and switches in the house on one screen, with live values and a chart of the last 24 hours.
- **Dashboards and floor plans.** Build your own dashboards, or upload a floor plan and pin each sensor and switch to the spot where it really is.
- **Automations without programming.** A rule is drawn as blocks connected by lines: when this sensor changes and that condition holds, switch this light on. Rules can wait, run at set times of the week, call a web address or start from a button in the app. Pieces you use often can be saved as functions and reused.
- **Works with devices you already own.** Shelly relays and blinds, Zigbee sensors, Samsung SmartThings and self-made ESP32 boards all appear the same way.
- **Information from outside the house.** Weather forecast and official weather warnings, sunrise and sunset, outdoor air quality, and whether anyone is home, judged by which phones are connected to the home Wi-Fi.
- **Notifications.** Any automation can send a push notification to your phone.
- **Android widgets.** Chosen values and switches right on the home screen, without opening anything.
- **Easy setup of self-made devices.** A new board that cannot reach Wi-Fi opens its own network. You connect to it with a phone, fill in the Wi-Fi name, the password and the server address, and the board registers itself together with all its sensors. New firmware installs over the air.
- **Device health.** The server regularly checks that every device still answers, and a self-made board reports when one of its sensors stops measuring.
- **Your data stays home.** No cloud account and no subscription. Nothing leaves the house unless you send it out.

## How it works

At the center is the Conectify server. Every device and every service keeps a connection open to it, and everything that happens in the house travels through it as a small message called an event. A thermometer sends an event with a new temperature. When you press a switch in the app, the app sends an event addressed to that switch. The server stores every event in the database and passes it on to whoever is interested in it.

Around the server there are small independent services, each doing one job. Some of them connect a family of devices: the Shelly service talks to Shelly relays, the MQTT service to Zigbee devices through zigbee2mqtt, the SmartThings service to Samsung air conditioners on the home network. Others bring information from outside (weather, air quality, presence at home) or do something with the events (automations, push notifications, history for the charts). Each service registers itself on the server as a device with its own sensors and actuators, so the rest of the system never needs to know where a value came from. A new integration means a new service. The server stays the same.

Self-made devices run firmware built on the Conectify ESP library. The library takes care of the boring parts: Wi-Fi, registration on the server, keeping the connection alive, the setup web page, storing the configuration and firmware updates. The program for a particular board only describes its sensors and actuators and reads the hardware.

Automations run in their own service. It listens to the sensors your rules use, evaluates the rules and, when an output changes, sends an event to the actuator, the same way the app does when you press a button.

The web app loads the current state of the house when a page opens and from then on receives every change over its own connection to the server, so values on the screen move as they change in the house.

## Architecture

The rest of this document is for people who want to run, change or extend Conectify.

### Components

```
  ESP32 / ESP8266 boards --------------------------------------+
  Shelly devices ---- websocket ---> Shelly service -----------+
  Shelly Gen1 <------ HTTP poll ---> (same service)            |
  Zigbee -> zigbee2mqtt --- MQTT --> MQTTTasker ---------------+
  Samsung AC <---- CoAP-DTLS ----> SmartThings service --------+   websocket: events
  Weather, AQIScraper, OccupancyCheck -------------------------+   REST: registration
  Automatization, Pushover, History, Android ------------------+
                                                               |
                                                               v
                                                    +----------------------+
                                                    |   Conectify server   |
                                                    | event hub + REST API |
                                                    +----------------------+
                                                               ^       |
  Browser (Angular UI) -------- websocket: live values --------+       v
       |                                                           PostgreSQL
       +--- HTTP ---> server REST API, Services.UI, History,
                      Dashboard, Automatization

  Android widget app --- HTTP ---> Services.Android
```

Everything is .NET 10 / ASP.NET Core except the web UI (Angular 22), the firmware library (Arduino C++) and the Android app (Kotlin). All .NET projects share one database model (`Conectify.Database`, EF Core with Npgsql).

| Project | Role |
| --- | --- |
| `Conectify` | The server: websocket hub, event routing, REST API, device status checks, firmware update registry |
| `Conectify.Database` | EF Core models and migrations of the shared PostgreSQL database |
| `Conectify.Shared.Library` | API models, constants, event types, HTTP helper, tracing helper |
| `Conectify.Shared.Maps` | Mapping profiles between database, API and websocket models |
| `Conectify.Shared.Services` | Telemetry and logging setup shared by all .NET hosts |
| `Services/Conectify.Services.Library` | Base for every service: registration, websocket client, watchdog, health check |
| `Services/*` | The individual services, see below |
| `Conectify.Services.OccupancyCheck` | Presence detection service |
| `Conectify.UI` | Web app |
| `Conectify.Esp.Library` | Firmware library for ESP32 and ESP8266 boards |
| `Conectify.Android` | Android home-screen widgets |

### Data model

- **Device**: anything that holds a connection to the server. A physical board is a device, and so is every service.
- **Sensor**: a source of values. Each sensor belongs to a device (`SourceDeviceId`).
- **Actuator**: something that can be controlled. It belongs to a device and points to a sensor (`SensorId`) whose values describe its current state. Reading an actuator means reading the latest value of that sensor, controlling it means sending an `Action` event with the actuator as the destination. The owner then reports the new state as a value of the sensor.
- **Metadata**: typed values attached to a device, sensor or actuator. A metadata type has a name, a code and an `Exclusive` flag. The attachment (`MetadataConnector`) carries `NumericValue`, `StringValue`, `TypeValue`, `Unit` and a `MinVal`-`MaxVal` range. An exclusive type can be attached to an item once, a non-exclusive one several times as long as the ranges do not overlap. The UI uses metadata for visibility, icons, IO types and to group the actuators of one blind (`CoverDown`, `CoverTilt`, `CoverPosition`). Services can register their own metadata together with their sensors and actuators.
- **Preference**: a subscription of a device to an event type, optionally limited to one source.
- **Event**: every event that went through the server, append only.
- **Software, SoftwareVersion, DeviceVersion**: which firmware each board runs and which builds exist.
- Tables owned by single services: dashboards and floor plan images, Shelly devices, SmartThings devices and tokens, Android widget configuration. The automation rules live in a separate database context of the Automatization service.

### Events and the websocket protocol

A device or service connects to `GET /api/websocket/{deviceId}` on the server. Every message in both directions is one JSON event:

```json
{
  "id": "0b4a7c2e-1f3d-4e5a-9b6c-7d8e9f0a1b2c",
  "type": "Value",
  "name": "Temperature",
  "unit": "°C",
  "stringValue": "",
  "numericValue": 21.4,
  "timeCreated": 1765540800000,
  "sourceId": "5f2e8d1a-3c4b-4a6d-8e9f-0a1b2c3d4e5f",
  "destinationId": null
}
```

| Type | Typical sender | Meaning |
| --- | --- | --- |
| `Value` | owner of a sensor | A new reading. `sourceId` is the sensor. |
| `Action` | UI, automation, widget | Request to set an actuator. `destinationId` is the actuator, the requested state is in `numericValue` / `stringValue`. |
| `ActionResponse` | owner of an actuator | Answer to an action. |
| `Command` | server, services | Control message for a device: `activitycheck`, `update`, `reboot`, settings of a board, `connectioncheck` of the services watchdog. `destinationId` is the device. |
| `CommandResponse` | device | Answer to a command, for example `active` or `broken` to `activitycheck`. |

`timeCreated` is Unix time in milliseconds.

When an event arrives, the server's `PipelineService` picks the recipients:

1. Every connected device whose preferences match: it is subscribed to everything (type `all`), or it has a preference for this event type with no source or with this source.
2. If the event has a `destinationId`, the owner of the destination is added. The owner is looked up in the database, in this order: an actuator gives its `SourceDeviceId`, a sensor its `SourceDeviceId`, a device is its own owner. The lookup goes to the database on purpose, because a sensor or actuator can change owners (a Shelly taken over by the Shelly service is registered again under it).

The event is sent to all recipients in parallel and then saved to the `Events` table. A slow recipient does not hold up the others.

Registration is plain REST and is idempotent, so devices simply repeat it after every reconnect:

| Endpoint | Purpose |
| --- | --- |
| `POST /api/device`, `/api/sensors`, `/api/actuators` | Create or update a device, sensor or actuator |
| `POST /api/{device,sensors,actuators}/metadata` | Attach or update metadata |
| `GET /api/{device,sensors,actuators}/{id}/metadata` | Read metadata of an item |
| `GET /api/{device,sensors,actuators}/all`, `/{id}`, `/filter` | Browse the registry |
| `GET /api/sensors/lastvalue/{id}` | Last known value of a sensor, the boards restore their state from it |
| `POST /api/subscribe/{deviceId}` | Set preferences |
| `POST /api/websocket/{id}/insert` | Process a message as if it came over the websocket of that device |
| `GET /api/update/...` | Firmware build registry |
| `GET /api/system/Ping`, `/Version`, `/Time` | Basic checks, the boards take their clock from `/Time` |

Once an hour the server sends `activitycheck` to every connected device. A device answers `active`; an ESP board answers `broken` when one of its sensors stopped updating. When metadata change, the server asks Services.UI to reload its cache (`POST /api/ui/refresh`).

### Services library

Every .NET service is built on `Conectify.Services.Library`:

```csharp
builder.Services.UseConectifyWebsocket<Configuration, DeviceData>();
...
await app.Services.ConnectToConectifyServer();
```

`DeviceData` (an `IDeviceData`) declares what the service is on the server: the device, its sensors, actuators, preferences and metadata. `ConnectToConectifyServer` registers all of it over REST and opens the websocket. On top of that the library gives every service:

- a websocket client that reconnects on its own,
- a `ConnectionWatchdog` that regularly sends a `connectioncheck` command to its own device id through the server and restarts the service when the echo does not come back (a socket can look open and still be dead),
- a `/health` endpoint that reports the state of the websocket,
- OpenTelemetry and remote logging.

Common configuration (`ConfigurationBase`):

| Key | Meaning |
| --- | --- |
| `ServerUrl` | REST address of the server, for example `http://server:5000` |
| `WebsocketUrl` | Websocket address of the server, for example `ws://server:5000` |
| `DeviceId` | Fixed id of the service on the server. Set it, otherwise the service gets a new id on every start. |
| `ExternalAddress` | Host (and port) under which the service is reachable from the LAN. The Apps page links to it. Under Docker the autodetected address is the container's own, so set it there. |
| `Watchdog:Enabled`, `StartDelaySeconds`, `CheckIntervalSeconds`, `SilenceThresholdSeconds` | Watchdog settings. Defaults: on, 60 s after start, a probe every 30 s, restart after 120 s without an echo. |

A service uses the websocket only when it needs live events. Services.UI and Services.Dashboard do not have one: the browser receives live values directly from the server.

### Services

| Service | Folder | Websocket | What it does |
| --- | --- | --- | --- |
| History | `Services/Conectify.Service.History` | yes | Keeps the last 24 hours of values of every source in memory, plus the last known value of each source regardless of age, so idle actuators still show their state. Warms up from the database in the background, then lives on websocket events. Serves `GET /api/data/{id}/values`, `/latest`, `POST /api/data/latest-batch` and `/bundle`. |
| UI | `Services/Conectify.Services.UI` | no | Backend of the web app. Builds what a page shows when it opens: latest values from History, names and metadata from the database (cached, reloaded every 10 minutes and on request from the server). |
| Dashboard | `Services/Conectify.Services.Dashboard` | no | Stores dashboard layouts and floor plan images. |
| Automatization | `Services/Conectify.Services.Automatization` | yes | The rule engine, see below. Has its own database context and migrations. |
| Shelly | `Services/Conectify.Services.Shelly` | yes | Shelly devices (Gen2 and newer) connect to its `/ws` endpoint through their outbound websocket setting. Maps switches, covers including tilt, power metering and detached inputs to sensors and actuators. Models with a mapping: 1 Gen3, 1PM Pro, 2PM Gen3, PM Gen3, Pro 3, 3EM, i4. Gen1 devices have no outbound websocket: they are added by address on the service's page and polled over HTTP every 5 s. Their action URLs (Output switched ON / OFF) can point at `/api/gen1/changed`, so that a change made on the device shows up at once. Gen1 models with a mapping: Plug, Plug S, Plug US, Plug E. Restricted login on the device has to be off. |
| MQTTTasker | `Services/Conectify.Services.MQTTTasker` | yes | Subscribes to `zigbee2mqtt/#`, registers the Zigbee devices the bridge reports and sends their readings as sensor values. So far it decodes contact (door and window) sensors. |
| SmartThings | `Services/Conectify.Services.SmartThings` | yes | Controls Samsung air conditioners over CoAP-DTLS on the home network, without the SmartThings cloud: power and target temperature, plus room temperature, mode and humidity as sensors. Units are added by address on the service's page. Needs a client certificate, minted once; see the service's README. |
| Weather | `Services/Conectify.Services.Weather` | yes | Forecast from Open-Meteo, weather warnings from MeteoAlarm (Czech feed, region configurable), day and night from a local sunrise/sunset calculation. |
| AQIScraper | `Services/Conectify.Services.AQIScraper` | yes | Outdoor air quality index from the Czech Hydrometeorological Institute (CHMI). |
| Pushover | `Services/Conectify.Services.Pushover` | yes | Sends events addressed to its actuator as Pushover notifications. |
| Android | `Services/Conectify.Services.Android` | yes | Backend of the Android widgets: which items each widget shows (configured per user on its own web page), current values, switching of actuators. |
| OccupancyCheck | `Conectify.Services.OccupancyCheck` | yes | Opens the router's list of connected clients through a Selenium WebDriver and reports the house as occupied when one of the configured MAC addresses is present. |

### Automatization

A rule set is a graph. Every block has outputs and up to three kinds of inputs: values, a trigger (when to evaluate) and parameters. When an output changes, the new value travels along the lines to the next blocks.

| Block | What it does |
| --- | --- |
| ON EVENT | Entry point, fires on an event of a chosen type from a chosen sensor |
| OUTPUT | Sends an `Action` to an actuator |
| AND | True when all value inputs are true. The trigger input only says when to evaluate. |
| DECISION | Compares the input with a value or a parameter (`>`, `<`, `=`, `>=`, `<=`, `!=`) |
| SET VALUE | Replaces the value with a fixed one |
| SET DELAY | Passes the value on after a delay |
| RUN AT | Fires at given times on given days of the week |
| CALL HTTP | Calls a URL, optionally with the value in it |
| USER INPUT | A switch you control by hand in the UI that feeds the graph |
| Function | A saved subgraph with its own input and output ports, reusable in other rule sets |

Delays and timed blocks are run by a scheduler inside the service. The service subscribes to all events on the server and matches each one against its rules.

### Web UI

Angular 22 (NgModule based) with Angular Material, ECharts and Chart.js for charts, leader-line for the lines in the rule editor, and a service worker so it can be installed as an app on a phone.

| Route | Menu | Content |
| --- | --- | --- |
| `/dashboard` | Dashboard | Basic and grid dashboards, and map dashboards with sensors and actuators pinned on a floor plan |
| `/sensors` | Sensors | All sensors with their current value, detail with a 24 hour chart |
| `/actuators` | Devices | Everything that can be switched, including covers with position and tilt |
| `/device/:id` | Things | Devices with their sensors, actuators, control panel and metadata |
| `/automatization` | Automatization | Rule editor, functions and testing of rules |
| `/metadata` | Metadata | Metadata types and the metadata of a selected item |
| `/apps` | Apps | Links to the web pages of services and boards |

When a page opens, the UI takes its snapshot from Services.UI and charts from History. Layouts come from Dashboard, rules from Automatization, the registry from the server REST API. Live values come over the UI's own websocket to the server. Service addresses are compiled in from `src/environments/environment.prod.ts`. When the page is opened from another host than `localhost`, the server host in those addresses is replaced with the host of the page, so the same build works on the LAN and through a different hostname.

### ESP library

`Conectify.Esp.Library` is an Arduino library for ESP32 (tested mostly on ESP32-C3) and ESP8266. A board program declares its sensors and actuators, calls two functions and sets the values it reads:

```cpp
void DeclareSensors()
{
  GetGlobalVariables()->sensorsArr[0] = Sensor("BME680-Temperature", "Temperature", "°C");
  GetGlobalVariables()->sensorsArr[1] = Sensor("BME680-Humidity", "Humidity", "%rH");
}

void setup()
{
  StartupMandatoryRoutine(2, 0, DeclareSensors);  // 2 sensors, no actuators
  SetSoftwareId("RoomAQI");                      // optional, turns on firmware updates
}

void loop()
{
  LoopMandatoryRoutines();

  if (GetGlobalVariables()->SensoricTimer.IsTriggered())
  {
    GetGlobalVariables()->sensorsArr[0].SetNumericValue(ReadTemperature());
    GetGlobalVariables()->sensorsArr[1].SetNumericValue(ReadHumidity());
  }
}
```

An actuator is created over the sensor that carries its state (`Actuator(&sensor, "Relay")`) and gets a handler for incoming values with `RegisterFunctionForNumericValue` or `RegisterFunctionForStringValue`.

What the library does:

- **Wi-Fi and setup.** When the board cannot connect, it opens the open access point `ConectifyAP` at `192.168.4.1`. The access point turns off as soon as the Wi-Fi connects. The same setup page is available on the board's address in the LAN.
- **Configuration.** Wi-Fi, device id, name, server address and port, timers and debug output are stored in flash (`EEPRomHandler`) and can be set from the web page, over USB serial (`USBComm`) or by commands from the server.
- **Registration.** After every Wi-Fi connect the board registers its device, sensors and actuators over REST, loads the last known values from the server (so actuators do not need to remember their state) and takes the time from the server.
- **Websocket.** Connects to `/api/websocket/{id}/`, keeps it alive with pings and reconnects with a 1 to 10 second backoff.
- **Sensors.** A numeric value goes to the server only when it changes by more than 0.05, a string value when it changes. When to read the hardware is up to the board program; the configurable sensor timer is there for it. Actions and commands from the server are handled in `CommandHandler`.
- **Updates.** With a software id set, `Updater` regularly asks the update API configured in `Updater.cpp` for a newer build for this board (by software id and MAC address), downloads it and flashes it. The builds live in a separate GitHub repository. When the server scans that repository (`GET /api/update/manualScrape`) and finds a new build, it sends the `update` command, which only makes the boards check right away.

Dependencies: ArduinoJson and ArduinoWebsockets. The `.ino` in the library folder is a complete example: a room air quality sensor with a BME680 and an RGB LED.

### Android app

`Conectify.Android` is a Kotlin app with two home-screen widgets: a larger one with a list of values and switches, and a small carousel. Both refresh in the background (WorkManager) and send switch actions through Services.Android. Which items a widget shows is set on the configuration page served by Services.Android, per user and widget type.

### Persistence

PostgreSQL through EF Core 10 and Npgsql. The connection string is `ConnectionStrings:DatabaseString` (as an environment variable `ConnectionStrings__DatabaseString`). Models and migrations of the shared database are in `Conectify.Database`; the Automatization service has its own context and migrations. Migrations are applied with `dotnet ef database update` or by calling `GET /api/system/UpdateDatabase` on the server.

### Observability

- Logs, metrics and traces go out through the OpenTelemetry OTLP exporter, configured with the standard `OTEL_*` environment variables (`OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_SERVICE_NAME`, ...).
- Besides the ASP.NET Core, HttpClient and runtime instrumentation, important paths are wrapped in spans by `Tracing.Trace` (activity source `CustomTracing`), and the server records its own metrics (meter `CustomMeters`), for example how long it takes to deliver an event.
- Every .NET host exposes `/health`. Services with a websocket report unhealthy while the websocket is down.

### Deployment

Every .NET project with a Dockerfile builds into its own image based on `mcr.microsoft.com/dotnet/aspnet:10.0`. The build context is the repository root:

```
docker build -f Conectify/Dockerfile -t conectify-server .
docker build -f Services/Conectify.Services.Shelly/Dockerfile -t conectify-shelly .
docker build -f Conectify.UI/Dockerfile -t conectify-ui .
```

- The images listen on 8080 (`ASPNETCORE_HTTP_PORTS`). The server listens on 5000 as well (set in its `Program.cs`).
- The UI image builds the Angular app with Node and serves it from nginx.
- Each .NET image has a `HEALTHCHECK` that asks `/health` using bash only (no curl in the image). It tries the ports from `ASPNETCORE_HTTP_PORTS`, `ASPNETCORE_URLS` and their `DOTNET_` variants, then 8080, 80 and 5000, so it keeps working when the port is moved in compose.
- Configuration goes in through environment variables. Besides the common keys above, every service has its own `Configuration` class with its settings (sensor ids, API keys, MQTT broker, ...). The server needs `ConnectionStrings__DatabaseString`, `HistoryService`, `UiService`, `DeviceId` and, for the update registry, `GitToken`.
- OccupancyCheck needs a Selenium WebDriver at `http://localhost:4444/wd/hub`.

#### Example docker-compose

[`docker-compose.example.yml`](docker-compose.example.yml) runs the core of the system plus one integration. Copy it to `docker-compose.yml` in the repository root and change the passwords, the addresses and the ids. Its host ports for the server, History, Automatization, Dashboard and Services.UI are the ones the web UI is built with.

On an empty database apply the migrations once the containers are up: the shared schema with `GET http://localhost:5000/api/system/UpdateDatabase`, the rules of the Automatization service with `dotnet ef database update` in `Services/Conectify.Services.Automatization` (with `ConnectionStrings__DatabaseString` pointing to the same database). Then open the web UI on port 80.

### Building and testing

.NET (SDK 10):

```
dotnet build Conectify.sln
dotnet test Conectify.sln
```

Web UI:

```
cd Conectify.UI
npm ci
npm start                                        # dev server
npx ng test --watch=false --browsers=ChromeHeadless
npm run build
```

Firmware, with arduino-cli and the ESP32 or ESP8266 core installed:

```
arduino-cli compile --fqbn esp32:esp32:esp32c3 Conectify.Esp.Library
```

Android: open `Conectify.Android` in Android Studio, or build with Gradle.

GitHub Actions (`.github/workflows/dotnet.yml`) restores, builds and tests the .NET solution on Ubuntu with .NET 10 for every push and pull request to `main` and `feature/*`.

### Repository layout

```
Conectify/                         server
Conectify.Database/                shared EF Core model and migrations
Conectify.Shared.Library/          API models, constants, helpers
Conectify.Shared.Maps/             mapper
Conectify.Shared.Services/         telemetry and logging setup
Conectify.Services.OccupancyCheck/ presence detection
Services/
  Conectify.Services.Library/      base of all services
  Conectify.Service.History/
  Conectify.Services.UI/
  Conectify.Services.Dashboard/
  Conectify.Services.Automatization/
  Conectify.Services.Shelly/
  Conectify.Services.MQTTTasker/
  Conectify.Services.SmartThings/
  Conectify.Services.Weather/
  Conectify.Services.AQIScraper/
  Conectify.Services.Pushover/
  Conectify.Services.Android/
  *.Test/                          tests of the services
Conectify.UI/                      Angular web app
Conectify.Esp.Library/             Arduino library for the boards
Conectify.Android/                 Android widgets
*.Test/                            tests (xUnit, FakeItEasy, EF Core InMemory)
docker-compose.example.yml         example deployment
```
