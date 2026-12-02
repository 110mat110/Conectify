#ifndef ConstantsDeclarations_h
#define ConstantsDeclarations_h

#include <Arduino.h>

// Pointers to string literals instead of String objects: nothing is built at startup, no copy per .cpp file
// and identical texts are merged by the linker.
// The texts are the wire format of the server and of the web page, they must not change.

// Entity types
constexpr const char *IoTDeviceType = "Device";
constexpr const char *SensorType = "Sensor";
constexpr const char *CommandType = "Command";
constexpr const char *ActionType = "Action";
constexpr const char *ValueType = "Value";
constexpr const char *ActuatorType = "Actuator";
constexpr const char *CommandResponseType = "CommandResponse";
constexpr const char *ActionResponseType = "ActionResponse";

// JSON keys
constexpr const char *DTtype = "type";
constexpr const char *DTipAddress = "ipadress";
constexpr const char *DTmacAddress = "MacAdress";
constexpr const char *DTdeviceName = "name";
constexpr const char *DTtimeCreated = "timecreated";         // sent by the device
constexpr const char *DTtimeCreatedIncoming = "timeCreated"; // sent by the server (camelCase)
constexpr const char *DTid = "id";
constexpr const char *DTvalueName = "name";
constexpr const char *DTvalueUnit = "unit";
constexpr const char *DTstringValue = "stringValue";
constexpr const char *DTnumericValue = "numericValue";
constexpr const char *DTdestinationId = "destinationId";
constexpr const char *DTSensorName = "name";
constexpr const char *DTSourceDeviceId = "sourceDeviceId";
constexpr const char *DTResponseSourceId = "responseSourceId";
constexpr const char *DTSourceId = "sourceId";
constexpr const char *DTSensorId = "sensorId";
constexpr const char *DTActuatorId = "actuatorId";

// Server API
constexpr const char *httpPrefix = "http://";
constexpr const char *inputDeviceSuffix = "/api/device";
constexpr const char *inputSensorSuffix = "/api/sensors";
constexpr const char *inputActuatorSuffix = "/api/actuators";
constexpr const char *timeSuffix = "/api/system/time";
constexpr const char *inputWebSocketSuffix = "/api/websocket/";
constexpr const char *lastSensorValue = "/api/sensors/lastvalue/";

constexpr const char *HeaderContentType = "Content-Type";
constexpr const char *HeaderJsonContentType = "application/json";

// Commands (server, web page and USB)
constexpr const char *CommandWifiName = "wifiname";
constexpr const char *CommandWifiPassword = "wifipassword";
constexpr const char *CommandSetAddress = "setserveradress";
constexpr const char *CommandSetPort = "setserverport";
constexpr const char *CommandWifiRefreshTimer = "wifitimer";
constexpr const char *CommandSensorTimer = "sensortimer";
constexpr const char *CommandReboot = "reboot";
constexpr const char *CommandSetId = "setid";
constexpr const char *CommandSetName = "setname";
constexpr const char *CommandDebugMessage = "setdebugmessage";
constexpr const char *CommandClearEEPRom = "cleareeprom";
constexpr const char *CommandTriggerSensor = "triggersensor";
constexpr const char *CommandReconnectWifi = "reconnectwifi";
constexpr const char *CommandSaveToEEPRom = "eepromsave";
constexpr const char *CommandActivityCheck = "activitycheck";
constexpr const char *CommandSaveDevice = "savedevice";
constexpr const char *CommandUpdateAvailable = "update";

constexpr const char *CommandResponseActive = "active";
constexpr const char *CommandResponseBroken = "broken";

constexpr const char *HTMLPercentSign = "&#37;";
constexpr const char *HTMLDegreeSign = "&#176;";
// Shown instead of the stored WiFi password, so the web page never reveals it.
// Submitting the form with this value keeps the stored password.
constexpr const char *EmptyPassword = "-----";
constexpr const char *EmptyId = "00000000-0000-0000-0000-000000000000";

const char USBCommEndChar = '#';
const int HttpOKCode = 200;
const int IdStringLength = 37;
const int WiFiLength = 15;
const int ServerAddressLength = 35;
const int PortLength = 6;
const int UserInputStringLength = 30;
#endif
