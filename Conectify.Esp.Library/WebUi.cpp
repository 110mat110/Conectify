#if defined(ARDUINO_ARCH_ESP8266)
#include <ESP8266WiFi.h>
#include <ESP8266WebServer.h>
typedef ESP8266WebServer ConectifyWebServer;
#elif defined(ESP32)
#include <WiFi.h>
#include <WebServer.h>
typedef WebServer ConectifyWebServer;
#else
#error Architecture unrecognized by this code.
#endif

#include "WebUi.h"
#include "GlobalVariables.h"
#include "DebugMessageLib.h"
#include "EEPRomHandler.h"
#include "MainFunctions.h"
#include "CommandHandler.h"
#include "ConstantsDeclarations.h"

static const char CSS[] PROGMEM = R"rawliteral(
<style>body{margin:0;background:#0a0a0a;color:#e8eaed;font:14px system-ui,Roboto,sans-serif;line-height:1.4}header{display:flex;align-items:center;justify-content:space-between;gap:10px;height:52px;padding:0 16px;background:#1a1a1a;border-bottom:1px solid #2a2a2a}h1{margin:0;font-size:1.05rem}h4{margin:0 0 8px;font-size:.95rem;font-weight:500}.badge{font-size:.72rem;font-weight:600;padding:4px 10px;border-radius:99px;border:1px solid #2a2a2a;color:#808080}.badge.on{color:#38b000;border-color:#38b000}.badge.off{color:#ffbe0b;border-color:#ffbe0b}.wrap{max-width:960px;margin:0 auto;padding:16px 16px 40px}.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(240px,1fr));gap:14px;margin:16px 0}.card{background:#121212;border:1px solid #2a2a2a;border-radius:14px;padding:16px;margin-top:14px}.grid .card{margin-top:0}.mut{color:#808080;font-size:.8rem}.chip{display:inline-block;background:rgba(58,134,255,.08);border:1px solid rgba(58,134,255,.3);border-radius:10px;padding:2px 8px;font-size:13px;font-weight:500;color:#4fc3f7;margin:4px 0}form{display:grid;gap:6px}label{font-size:.7rem;text-transform:uppercase;color:#808080;margin-top:6px}input:not([type=checkbox]){background:#1e1e1e;border:1px solid #2a2a2a;border-radius:6px;color:#e8eaed;padding:9px 11px;font:inherit}input[type=checkbox]{accent-color:#3a86ff;width:16px;height:16px;margin:0}.row{display:flex;align-items:center;gap:8px;margin-top:8px}.row label{margin:0;text-transform:none;font-size:.85rem}button{font:inherit;font-weight:500;font-size:13px;color:#e8eaed;background:#1a1a1a;border:none;border-bottom:3px solid #3a86ff;border-radius:6px;padding:9px 14px;margin-top:10px}button.on{border-color:#38b000}button.off,button.danger{border-color:#ff006e}button.warn{border-color:#ffbe0b}.actrow{display:flex;gap:8px;margin-top:10px}.actrow button{flex:1;margin-top:0}.btns{display:flex;flex-wrap:wrap;gap:8px}.btns button{margin-top:0}.card details{border-top:1px solid #2a2a2a;margin-top:10px;padding-top:8px}summary{color:#808080;font-size:.78rem}details.card{margin-top:14px;padding-top:16px}details.card summary{font-size:.95rem;font-weight:500;color:#e8eaed}#toast{position:fixed;left:0;right:0;bottom:20px;margin:0 auto;width:fit-content;background:#1a1a1a;border:1px solid #3a86ff;padding:10px 16px;border-radius:10px;opacity:0;transition:opacity .2s}#toast.show{opacity:1}</style>
)rawliteral";

static const char INDEX_HTML[] PROGMEM = R"rawliteral(
<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>%deviceName%</title>%css%</head><body><header><h1>%deviceName%</h1>%wifi%</header><div class="wrap"><div class="grid">%sensors%</div><details class="card"><summary>Wi-Fi settings</summary><form action="/wifi" method="POST"><label>Wi-Fi SSID</label><input name="wifiname" value="%SSID%"><label>Wi-Fi password</label><input type="password" name="wifipassword" value="%password%"><button>Save Wi-Fi</button></form></details><details class="card"><summary>Device settings</summary><form action="/device" method="POST"><label>Name</label><input name="setname" value="%deviceName%"><label>Device ID</label><input name="setid" value="%deviceId%"><label>Server URL</label><input name="setserveradress" value="%serveradress%"><label>Server port</label><input type="number" name="setserverport" value="%setserverport%"><label>Refresh Wi-Fi every (s)</label><input type="number" name="wifitimer" value="%wifitimer%"><label>Refresh sensors every (s)</label><input type="number" name="sensortimer" value="%sensortimer%"><div class="row"><input type="checkbox" id="dbg" name="setdebugmessage" value="1" %debugmessage%><label for="dbg">Debug messages</label></div><button>Save device</button></form></details><div class="card"><h4>Actions</h4><div class="btns"><button onclick="ping()">Activity check</button><button class="warn" onclick="if(confirm('Reboot the device?'))act('/reboot.html','Rebooting device...')">Reboot</button><button class="danger" onclick="if(confirm('Erase ALL stored settings and reboot? This cannot be undone.'))act('/cleareeprom','Clearing EEPROM, device will reboot...')">Clear EEPROM</button></div></div></div><div id="toast"></div><script>function toast(m){var t=document.getElementById('toast');t.textContent=m;t.classList.add('show');clearTimeout(t._h);t._h=setTimeout(function(){t.classList.remove('show')},3000)}
function act(u,m){fetch(u,{method:'POST'}).catch(function(){});toast(m)}
function ping(){toast('Checking...');fetch('/activitycheck',{method:'POST'}).then(function(r){return r.text()}).then(function(x){toast('Device is '+x)}).catch(function(){toast('No response from device')})}</script></body></html>
)rawliteral";

static const char SENSOR_HTML[] PROGMEM = R"rawliteral(
<div class="card"><h4>{{deviceName}}</h4><div class="mut">{{ValueName}}</div><span class="chip">{{Value}} {{Unit}}</span>{{actuators}}<details><summary>Sensor setup</summary><form action="/sensorId" method="POST"><input type="hidden" name="idx" value="{{idx}}"><label>Sensor ID</label><input name="sensorId" value="{{deviceID}}"><button>Save</button></form></details></div>
)rawliteral";
static const char ACTUATOR_HTML[] PROGMEM = R"rawliteral(
<form class="actrow" action="/actuatorSet" method="POST"><input type="hidden" name="idx" value="{{aidx}}"><button class="on" name="stringValue" value="on">ON</button><button class="off" name="stringValue" value="off">OFF</button></form><details><summary>Actuator setup</summary><form action="/actuatorId" method="POST"><input type="hidden" name="idx" value="{{aidx}}"><label>Actuator ID</label><input name="actuatorId" value="{{actuatorId}}"><button>Save</button></form></details>
)rawliteral";

static ConectifyWebServer server(80);

static void Redirect()
{
    server.sendHeader("Location", "/");
    server.send(303);
}

static String SensorHtml(int idx);

// The response is chunked and an empty chunk ends it, so empty texts must not be sent
static void SendText(const char *text, size_t length)
{
    if (length > 0)
        server.sendContent(text, length);
}
static void SendText(const char *text)
{
    SendText(text, strlen(text));
}
static void SendText(const String &text)
{
    SendText(text.c_str(), text.length());
}

// Writes a template value. False for an unknown name.
static bool SendTemplateValue(const char *name)
{
    GlobalVariables *globals = GetGlobalVariables();
    BaseDevice &device = globals->baseDevice;

    if (!strcmp(name, "css"))
    {
        server.sendContent_P(CSS, strlen_P(CSS));
    }
    else if (!strcmp(name, "sensors"))
    {
        for (int i = 0; i < globals->sensorsArrSize; i++)
        {
            SendText(SensorHtml(i));
        }
    }
    else if (!strcmp(name, "SSID"))
        SendText(device.ssid);
    else if (!strcmp(name, "deviceId"))
        SendText(device.id);
    else if (!strcmp(name, "serveradress"))
        SendText(device.serverUrl);
    else if (!strcmp(name, "password"))
        SendText(EmptyPassword); // the stored password is never shown
    else if (!strcmp(name, "wifi"))
        SendText(IsWiFi() ? "<span class=\"badge on\">Wi-Fi connected</span>" : "<span class=\"badge off\">Access point mode</span>");
    else if (!strcmp(name, CommandWifiRefreshTimer))
        SendText(String(device.WiFiTimer));
    else if (!strcmp(name, CommandSensorTimer))
        SendText(String(device.SensorTimer));
    else if (!strcmp(name, CommandSetPort))
        SendText(device.port);
    else if (!strcmp(name, "debugmessage"))
        SendText(device.debugMessage ? "checked" : "");
    else if (!strcmp(name, "deviceName"))
        SendText(device.Name);
    else
        return false;
    return true;
}

static PGM_P FindPercent(PGM_P from, PGM_P end)
{
    for (; from < end; from++)
    {
        if (pgm_read_byte(from) == '%')
            return from;
    }
    return nullptr;
}

// Streams a template from flash, %name% is replaced by its value
static void SendTemplate(PGM_P html)
{
    server.setContentLength(CONTENT_LENGTH_UNKNOWN);
    server.send(200, "text/html", "");

    PGM_P position = html;
    PGM_P htmlEnd = html + strlen_P(html);
    while (position < htmlEnd)
    {
        PGM_P start = FindPercent(position, htmlEnd);
        PGM_P end = start != nullptr ? FindPercent(start + 1, htmlEnd) : nullptr;
        if (end == nullptr)
        {
            server.sendContent_P(position, htmlEnd - position);
            break;
        }

        if (start > position)
        {
            server.sendContent_P(position, start - position);
        }

        char name[32];
        size_t length = end - start - 1;
        if (length == 0 || length >= sizeof(name))
        {
            // not a placeholder, keep the first '%' and continue right after it
            server.sendContent_P(start, 1);
            position = start + 1;
            continue;
        }
        memcpy_P(name, start + 1, length);
        name[length] = '\0';
        SendTemplateValue(name); // unknown names are left out
        position = end + 1;
    }
    server.sendContent(""); // ends the chunked response
}

static String ActuatorHtml(Actuator &actuator, int idx)
{
    Sensor *sensor = actuator.GetSensor();
    String html = FPSTR(ACTUATOR_HTML);
    html.replace("{{ValueName}}", sensor->GetValueName());
    html.replace("{{Value}}", String(sensor->GetNumericValue()));
    html.replace("{{Unit}}", sensor->GetValueUnit());
    html.replace("{{actuatorId}}", actuator.id);
    html.replace("{{deviceName}}", actuator.GetName());
    html.replace("{{aidx}}", String(idx));
    html.replace("%", HTMLPercentSign);
    html.replace("°", HTMLDegreeSign);
    return html;
}

static String SensorHtml(int idx)
{
    GlobalVariables *globals = GetGlobalVariables();
    Sensor &sensor = globals->sensorsArr[idx];
    String html = FPSTR(SENSOR_HTML);
    html.replace("{{ValueName}}", sensor.GetValueName());
    html.replace("{{Value}}", String(sensor.GetNumericValue()));
    html.replace("{{Unit}}", sensor.GetValueUnit());
    html.replace("{{deviceID}}", sensor.id);
    html.replace("{{deviceName}}", sensor.GetName());
    html.replace("{{idx}}", String(idx));
    html.replace("%", HTMLPercentSign);
    html.replace("°", HTMLDegreeSign);

    String actuators = "";
    for (int i = 0; i < globals->actuatorArrSize; i++)
    {
        if (globals->actuatorsArr[i].IsSensorOfThis(sensor.id))
        {
            actuators += ActuatorHtml(globals->actuatorsArr[i], i);
        }
    }
    html.replace("{{actuators}}", actuators);
    return html;
}

static void HandleDeviceSettings()
{
    DebugMessage("Device settings");
    if (server.hasArg(CommandSetId))
        HandleCommand("", CommandSetId, 0, server.arg(CommandSetId));
    if (server.hasArg(CommandSetName))
        HandleCommand("", CommandSetName, 0, server.arg(CommandSetName));
    if (server.hasArg(CommandSetAddress))
        HandleCommand("", CommandSetAddress, 0, server.arg(CommandSetAddress));
    if (server.hasArg(CommandSetPort))
        HandleCommand("", CommandSetPort, 0, server.arg(CommandSetPort));
    if (server.hasArg(CommandWifiRefreshTimer))
        HandleCommand("", CommandWifiRefreshTimer, server.arg(CommandWifiRefreshTimer).toInt(), "");
    if (server.hasArg(CommandSensorTimer))
        HandleCommand("", CommandSensorTimer, server.arg(CommandSensorTimer).toInt(), "");
    HandleCommand("", CommandDebugMessage, server.hasArg(CommandDebugMessage) ? 1 : 0, "");
    Redirect();
    // saves and registers the device at the server, the page is already answered
    HandleCommand("", CommandSaveDevice, 0, "");
}

static void HandleReboot()
{
    server.send(200, "text/plain", "rebooting");
    HandleCommand("", CommandReboot, 0, "");
}

void StartWebServer()
{
    server.on("/", HTTP_GET, []()
              { SendTemplate(INDEX_HTML); });

    server.on("/wifi", HTTP_POST, []()
              {
    if (server.hasArg(CommandWifiName))
        HandleCommand("", CommandWifiName, 0, server.arg(CommandWifiName));
    if (server.hasArg(CommandWifiPassword))
        HandleCommand("", CommandWifiPassword, 0, server.arg(CommandWifiPassword));
    SaveBaseDevice(GetGlobalVariables()->baseDevice);
    Redirect();
    HandleCommand("", CommandReconnectWifi, 0, ""); });

    server.on("/reboot", HTTP_POST, HandleReboot);
    server.on("/reboot.html", HTTP_POST, HandleReboot);
    server.on("/reboot.html", HTTP_GET, []()
              {
    Redirect();
    HandleCommand("", CommandReboot, 0, ""); });

    server.on("/device", HTTP_POST, HandleDeviceSettings);
    server.on("/setup", HTTP_POST, HandleDeviceSettings);

    server.on("/actuatorSet", HTTP_POST, []()
              {
    DebugMessage("Actuator set");
    if (server.hasArg("idx") && server.hasArg(DTstringValue))
    {
      int idx = server.arg("idx").toInt();
      float numericValue = server.arg(DTstringValue) == "on" ? 100 : 0;
      if (idx >= 0 && idx < GetGlobalVariables()->actuatorArrSize)
      {
        GetGlobalVariables()->actuatorsArr[idx].SetActuatorValue(numericValue, "%");
      }
    }
    Redirect(); });

    server.on("/actuatorId", HTTP_POST, []()
              {
    DebugMessage("Actuator id set");
    if (server.hasArg("idx") && server.hasArg(DTActuatorId))
    {
      int idx = server.arg("idx").toInt();
      String strId = server.arg(DTActuatorId);
      if (idx >= 0 && idx < GetGlobalVariables()->actuatorArrSize && !strId.isEmpty())
      {
        strId.toCharArray(GetGlobalVariables()->actuatorsArr[idx].id, IdStringLength);
        GetGlobalVariables()->actuatorsArr[idx].isInitialized = true;
        SaveActuatorIDs(GetGlobalVariables()->actuatorsArr, GetGlobalVariables()->actuatorArrSize);
      }
    }
    Redirect(); });

    server.on("/sensorId", HTTP_POST, []()
              {
    DebugMessage("Sensor id set");
    if (server.hasArg("idx") && server.hasArg(DTSensorId))
    {
      int idx = server.arg("idx").toInt();
      String strId = server.arg(DTSensorId);
      if (idx >= 0 && idx < GetGlobalVariables()->sensorsArrSize && !strId.isEmpty())
      {
        strId.toCharArray(GetGlobalVariables()->sensorsArr[idx].id, IdStringLength);
        GetGlobalVariables()->sensorsArr[idx].isInitialized = true;
        SaveSensorIDs(GetGlobalVariables()->sensorsArr, GetGlobalVariables()->sensorsArrSize);
      }
    }
    Redirect(); });

    server.on("/activitycheck", HTTP_POST, []()
              { server.send(200, "text/plain", IsDeviceHealthy() ? CommandResponseActive : CommandResponseBroken); });

    server.on("/cleareeprom", HTTP_POST, []()
              {
    server.send(200, "text/plain", "clearing");
    HandleCommand("", CommandClearEEPRom, 0, ""); });

    server.begin();
    DebugMessage("Webserver started");
}

void HandleWebServer()
{
    server.handleClient();
}
