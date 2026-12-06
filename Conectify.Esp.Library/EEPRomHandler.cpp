#include <Arduino.h>
#include "EEPRomHandler.h"
#include "BaseDevice.h"
#include "DebugMessageLib.h"
#include "Sensors.h"
#include "GlobalVariables.h"

namespace
{
  // Configuration as one block, the layout of BaseDevice written by library versions up to 2026-12
  // (NVS key "baseDevice" on ESP32, EEPROM offset 3 on ESP8266). Frozen: it must not follow changes of BaseDevice.
  struct StoredConfigV1
  {
    char id[37];
    char ssid[15];
    char password[15];
    char serverUrl[35];
    char port[6];
    bool debugMessage;
    int WiFiTimer;
    int SensorTimer;
    char Name[30];
  };
  static_assert(sizeof(StoredConfigV1) == 152, "the stored configuration layout must not change");

  struct StoredId
  {
    char id[IdStringLength];
    uint32_t hash; // 0 = unknown (data of older versions), such an ID is matched by position only
  };

  const int MaxStoredIds = 255;

  // Copies a text field that does not have to be terminated
  void CopyField(char *destination, size_t destinationSize, const char *source, size_t sourceSize)
  {
    size_t length = strnlen(source, sourceSize);
    if (length >= destinationSize)
      length = destinationSize - 1;
    memcpy(destination, source, length);
    destination[length] = '\0';
  }

  void ConfigToDevice(const StoredConfigV1 &config, BaseDevice &device)
  {
    CopyField(device.id, sizeof(device.id), config.id, sizeof(config.id));
    CopyField(device.ssid, sizeof(device.ssid), config.ssid, sizeof(config.ssid));
    CopyField(device.password, sizeof(device.password), config.password, sizeof(config.password));
    CopyField(device.serverUrl, sizeof(device.serverUrl), config.serverUrl, sizeof(config.serverUrl));
    CopyField(device.port, sizeof(device.port), config.port, sizeof(config.port));
    CopyField(device.Name, sizeof(device.Name), config.Name, sizeof(config.Name));
    device.debugMessage = config.debugMessage;
    device.WiFiTimer = config.WiFiTimer;
    device.SensorTimer = config.SensorTimer;
  }

#if !defined(ESP32) // used by the EEPROM storage only
  void DeviceToConfig(const BaseDevice &device, StoredConfigV1 &config)
  {
    memset(&config, 0, sizeof(config));
    CopyField(config.id, sizeof(config.id), device.id, sizeof(device.id));
    CopyField(config.ssid, sizeof(config.ssid), device.ssid, sizeof(device.ssid));
    CopyField(config.password, sizeof(config.password), device.password, sizeof(device.password));
    CopyField(config.serverUrl, sizeof(config.serverUrl), device.serverUrl, sizeof(device.serverUrl));
    CopyField(config.port, sizeof(config.port), device.port, sizeof(device.port));
    CopyField(config.Name, sizeof(config.Name), device.Name, sizeof(device.Name));
    config.debugMessage = device.debugMessage;
    config.WiFiTimer = device.WiFiTimer;
    config.SensorTimer = device.SensorTimer;
  }
#endif

  bool IsTerminated(const char *field, size_t size)
  {
    return strnlen(field, size) < size;
  }

  // A block written by an older version, or garbage of an erased flash?
  bool IsValidLegacyConfig(const StoredConfigV1 &config)
  {
    return IsTerminated(config.id, sizeof(config.id)) && IsTerminated(config.ssid, sizeof(config.ssid)) &&
           IsTerminated(config.password, sizeof(config.password)) && IsTerminated(config.serverUrl, sizeof(config.serverUrl)) &&
           IsTerminated(config.port, sizeof(config.port)) && IsTerminated(config.Name, sizeof(config.Name)) &&
           config.ssid[0] != '\0';
  }

  // Stored data, read as a whole
  struct Record
  {
    bool hasConfig = false;
    StoredConfigV1 config{};
    StoredId *sensors = nullptr;
    int sensorCount = 0;
    StoredId *actuators = nullptr;
    int actuatorCount = 0;

    ~Record()
    {
      delete[] sensors;
      delete[] actuators;
    }
  };

  // Data of library versions up to 2026-02, written with the EEPROM library (ESP8266: flash sector, ESP32: NVS blob):
  // sensor count, actuator count, unused byte, configuration (StoredConfigV1), then 37 bytes per ID, sensors first
  const int LegacyCountsOffset = 0;
  const int LegacyConfigOffset = 3;
  const int LegacyIdsOffset = LegacyConfigOffset + sizeof(StoredConfigV1);

  void CopyLegacyId(StoredId &stored, const uint8_t *id)
  {
    memcpy(stored.id, id, IdStringLength);
    stored.id[IdStringLength - 1] = '\0';
    stored.hash = 0;
  }

  // Reads the legacy EEPROM data into the record. False when there is nothing valid.
  bool ParseLegacyImage(const uint8_t *image, int size, Record &record)
  {
    if (size < LegacyIdsOffset)
      return false;
    StoredConfigV1 config;
    memcpy(&config, image + LegacyConfigOffset, sizeof(config));
    if (!IsValidLegacyConfig(config))
      return false;

    record.hasConfig = true;
    record.config = config;

    int sensorCount = image[LegacyCountsOffset] == 0xFF ? 0 : image[LegacyCountsOffset];
    int actuatorCount = image[LegacyCountsOffset + 1] == 0xFF ? 0 : image[LegacyCountsOffset + 1];
    int maxIds = (size - LegacyIdsOffset) / IdStringLength;
    record.sensorCount = min(sensorCount, maxIds);
    record.actuatorCount = min(actuatorCount, maxIds - record.sensorCount);
    record.sensors = new StoredId[record.sensorCount > 0 ? record.sensorCount : 1];
    record.actuators = new StoredId[record.actuatorCount > 0 ? record.actuatorCount : 1];
    const uint8_t *id = image + LegacyIdsOffset;
    for (int i = 0; i < record.sensorCount; i++, id += IdStringLength)
      CopyLegacyId(record.sensors[i], id);
    for (int i = 0; i < record.actuatorCount; i++, id += IdStringLength)
      CopyLegacyId(record.actuators[i], id);
    return true;
  }

  void DebugPrintConfig(const BaseDevice &device)
  {
    DebugMessage("--------CONFIGURATION-------");
    DebugMessage(device.id);
    DebugMessage(device.ssid);
    DebugMessage(DebugSecret(device.password)); // SECURITY: see DEBUG_PRINT_SECRETS
    DebugMessage(device.serverUrl);
    DebugMessage(String(device.SensorTimer));
    DebugMessage(String(device.WiFiTimer));
    DebugMessage(device.Name);
    DebugMessage("--------END CONFIGURATION------------");
  }

  uint32_t DeclarationHash(const String &first, const String &second)
  {
    // FNV-1a
    uint32_t hash = 2166136261UL;
    for (size_t i = 0; i < first.length(); i++)
    {
      hash = (hash ^ (uint8_t)first[i]) * 16777619UL;
    }
    hash = (hash ^ 0x1F) * 16777619UL;
    for (size_t i = 0; i < second.length(); i++)
    {
      hash = (hash ^ (uint8_t)second[i]) * 16777619UL;
    }
    return hash == 0 ? 1 : hash;
  }

  uint32_t DeclarationHash(Sensor &sensor)
  {
    return DeclarationHash(sensor.GetName(), sensor.GetValueName());
  }

  uint32_t DeclarationHash(Actuator &actuator)
  {
    return DeclarationHash(actuator.GetName(), actuator.GetSensor() != nullptr ? actuator.GetSensor()->GetName() : String());
  }

  // Assigns the stored IDs to the declared entities. match[i] is the stored index for entity i, or -1.
  //  1. the same declaration at the same position (or a stored ID without a hash, data of older versions)
  //  2. the same declaration at another position (declarations were reordered)
  //  3. the ID at the same position (the entity was renamed)
  void MatchStoredIds(const uint32_t *hashes, int count, const StoredId *stored, int storedCount, int16_t *match)
  {
    bool *claimed = new bool[storedCount > 0 ? storedCount : 1]();
    auto usable = [&](int s)
    { return s < storedCount && !claimed[s] && stored[s].id[0] != '\0'; };

    for (int i = 0; i < count; i++)
    {
      match[i] = -1;
      if (usable(i) && (stored[i].hash == hashes[i] || stored[i].hash == 0))
      {
        match[i] = i;
        claimed[i] = true;
      }
    }

    for (int i = 0; i < count; i++)
    {
      for (int s = 0; match[i] < 0 && s < storedCount; s++)
      {
        if (usable(s) && stored[s].hash == hashes[i])
        {
          match[i] = s;
          claimed[s] = true;
        }
      }
    }

    for (int i = 0; i < count; i++)
    {
      if (match[i] < 0 && usable(i))
      {
        match[i] = i;
        claimed[i] = true;
      }
    }

    delete[] claimed;
  }
}

// ---------- Storage backend ----------
#if defined(ESP32)
#include <Preferences.h>

namespace
{
  Preferences prefs;
  const char *Namespace = "device"; // namespace for all saved data
  const uint32_t ConfigVersion = 1;
  // NVS keys have at most 15 characters
  const char *KeyVersion = "cfgVersion";
  const char *KeyLegacyBaseDevice = "baseDevice"; // whole BaseDevice of versions 2026-02 .. 2026-12, kept for a downgrade
  const char *LegacyEepromName = "eeprom";        // NVS namespace and key of the EEPROM library, versions up to 2026-02

  void PutString(const char *key, const char *value)
  {
    if (!prefs.isKey(key) || prefs.getString(key) != value)
      prefs.putString(key, value);
  }
  void PutInt(const char *key, int32_t value)
  {
    if (!prefs.isKey(key) || prefs.getInt(key) != value)
      prefs.putInt(key, value);
  }
  void PutUInt(const char *key, uint32_t value)
  {
    if (!prefs.isKey(key) || prefs.getUInt(key) != value)
      prefs.putUInt(key, value);
  }
  void PutBool(const char *key, bool value)
  {
    if (!prefs.isKey(key) || prefs.getBool(key) != value)
      prefs.putBool(key, value);
  }
  void GetString(const char *key, char *buffer, size_t size)
  {
    buffer[0] = '\0';
    if (prefs.isKey(key))
    {
      String value = prefs.getString(key);
      CopyField(buffer, size, value.c_str(), value.length() + 1);
    }
  }

  void WriteConfig(const BaseDevice &device)
  {
    prefs.begin(Namespace, false);
    PutString("id", device.id);
    PutString("ssid", device.ssid);
    PutString("password", device.password);
    PutString("server", device.serverUrl);
    PutString("port", device.port);
    PutBool("debug", device.debugMessage);
    PutInt("wifiTimer", device.WiFiTimer);
    PutInt("sensorTimer", device.SensorTimer);
    PutString("name", device.Name);
    PutUInt(KeyVersion, ConfigVersion);
    prefs.end();
  }

  int ReadStoredIds(bool sensors, StoredId *&ids)
  {
    const char *idFormat = sensors ? "sensor%d" : "actuator%d";
    const char *hashFormat = sensors ? "sensorHash%d" : "actuatorHash%d";

    prefs.begin(Namespace, true);
    int count = prefs.getUInt(sensors ? "sensorCount" : "actuatorCount", 0);
    if (count > MaxStoredIds)
      count = MaxStoredIds;

    ids = new StoredId[count > 0 ? count : 1];
    for (int i = 0; i < count; i++)
    {
      char key[16];
      snprintf(key, sizeof(key), idFormat, i);
      GetString(key, ids[i].id, sizeof(ids[i].id));
      snprintf(key, sizeof(key), hashFormat, i);
      ids[i].hash = prefs.getUInt(key, 0);
    }
    prefs.end();
    return count;
  }

  void WriteStoredIds(bool sensors, const StoredId *ids, int count)
  {
    const char *idFormat = sensors ? "sensor%d" : "actuator%d";
    const char *hashFormat = sensors ? "sensorHash%d" : "actuatorHash%d";

    prefs.begin(Namespace, false);
    PutUInt(sensors ? "sensorCount" : "actuatorCount", count);
    for (int i = 0; i < count; i++)
    {
      char key[16];
      snprintf(key, sizeof(key), idFormat, i);
      PutString(key, ids[i].id);
      snprintf(key, sizeof(key), hashFormat, i);
      PutUInt(key, ids[i].hash);
    }
    prefs.end();
  }

  // The EEPROM library of the ESP32 core keeps its data as one NVS blob
  bool ReadLegacyEeprom(Record &record)
  {
    Preferences eeprom;
    if (!eeprom.begin(LegacyEepromName, true))
      return false;
    size_t size = eeprom.getBytesLength(LegacyEepromName);
    uint8_t *image = new uint8_t[size > 0 ? size : 1];
    bool found = size > 0 && eeprom.getBytes(LegacyEepromName, image, size) == size &&
                 ParseLegacyImage(image, size, record);
    delete[] image;
    eeprom.end();
    return found;
  }

  // Older versions stored the configuration as one block: 2026-02 .. 2026-12 in this namespace (the IDs already
  // under the current keys), before that with the EEPROM library. Both stay as they are, so a downgrade still finds them.
  bool MigrateLegacy(BaseDevice &device)
  {
    Record legacy;
    prefs.begin(Namespace, true);
    legacy.hasConfig = prefs.getBytesLength(KeyLegacyBaseDevice) == sizeof(legacy.config) &&
                       prefs.getBytes(KeyLegacyBaseDevice, &legacy.config, sizeof(legacy.config)) == sizeof(legacy.config) &&
                       IsValidLegacyConfig(legacy.config);
    prefs.end();
    if (!legacy.hasConfig && !ReadLegacyEeprom(legacy))
      return false;

    ConfigToDevice(legacy.config, device);
    DebugMessage("Migrating the configuration of an older version");
    WriteConfig(device);
    if (legacy.sensorCount > 0)
      WriteStoredIds(true, legacy.sensors, legacy.sensorCount);
    if (legacy.actuatorCount > 0)
      WriteStoredIds(false, legacy.actuators, legacy.actuatorCount);
    return true;
  }

  bool ReadConfig(BaseDevice &device)
  {
    prefs.begin(Namespace, true);
    bool found = prefs.isKey(KeyVersion);
    if (found)
    {
      GetString("id", device.id, sizeof(device.id));
      GetString("ssid", device.ssid, sizeof(device.ssid));
      GetString("password", device.password, sizeof(device.password));
      GetString("server", device.serverUrl, sizeof(device.serverUrl));
      GetString("port", device.port, sizeof(device.port));
      GetString("name", device.Name, sizeof(device.Name));
      device.debugMessage = prefs.getBool("debug", false);
      device.WiFiTimer = prefs.getInt("wifiTimer", 0);
      device.SensorTimer = prefs.getInt("sensorTimer", 0);
    }
    prefs.end();

    // without a WiFi network the configuration can be the result of a missed migration, the old data is tried again
    if (found && device.ssid[0] != '\0')
      return true;
    return MigrateLegacy(device) || found;
  }

  void ClearAll()
  {
    prefs.begin(Namespace, false);
    prefs.clear(); // clears the entire namespace, including the block of older versions
    prefs.end();

    // the data of the EEPROM library too, so the migration cannot bring the old configuration back
    Preferences eeprom;
    if (eeprom.begin(LegacyEepromName, false))
    {
      eeprom.clear();
      eeprom.end();
    }
  }
}

#else
#include <EEPROM.h>

namespace
{
  // EEPROM layout
  //   0 .. 511  data of library versions up to 2026-12 (see LegacyIdsOffset).
  //             Only read once for the migration, kept for a downgrade.
  //   512 ..    RecordHeader, StoredConfigV1, sensor IDs, actuator IDs
  const int RecordOffset = 512;
  const int StorageSize = 2048;
  const uint32_t RecordMagic = 0x59464E43; // "CNFY"
  const uint8_t RecordVersion = 1;
  const uint8_t FlagHasConfig = 0x01;

  struct RecordHeader
  {
    uint32_t magic;
    uint8_t version;
    uint8_t sensorCount;
    uint8_t actuatorCount;
    uint8_t flags;
  };

  const int RecordIdsOffset = RecordOffset + sizeof(RecordHeader) + sizeof(StoredConfigV1);
  const int MaxRecordIds = (StorageSize - RecordIdsOffset) / sizeof(StoredId);

  void ReadIdList(int offset, int count, StoredId *&ids)
  {
    ids = new StoredId[count > 0 ? count : 1];
    for (int i = 0; i < count; i++)
    {
      EEPROM.get(offset + i * sizeof(StoredId), ids[i]);
      ids[i].id[IdStringLength - 1] = '\0';
    }
  }

  void WriteRecord(const Record &record)
  {
    int sensorCount = min(record.sensorCount, MaxRecordIds);
    int actuatorCount = min(record.actuatorCount, MaxRecordIds - sensorCount);
    if (sensorCount + actuatorCount < record.sensorCount + record.actuatorCount)
    {
      DebugMessage("Not enough space to store all IDs!");
    }

    RecordHeader header = {RecordMagic, RecordVersion, (uint8_t)sensorCount, (uint8_t)actuatorCount, (uint8_t)(record.hasConfig ? FlagHasConfig : 0)};
    EEPROM.put(RecordOffset, header);
    EEPROM.put(RecordOffset + sizeof(RecordHeader), record.config);
    int offset = RecordIdsOffset;
    for (int i = 0; i < sensorCount; i++, offset += sizeof(StoredId))
      EEPROM.put(offset, record.sensors[i]);
    for (int i = 0; i < actuatorCount; i++, offset += sizeof(StoredId))
      EEPROM.put(offset, record.actuators[i]);
    EEPROM.commit();
  }

  // EEPROM.begin must have been called
  void ReadRecord(Record &record)
  {
    RecordHeader header;
    EEPROM.get(RecordOffset, header);
    if (header.magic != RecordMagic || header.version != RecordVersion)
    {
      if (ParseLegacyImage(EEPROM.getConstDataPtr(), RecordOffset, record))
      {
        DebugMessage("Migrating the configuration of an older version");
        WriteRecord(record);
      }
      return;
    }

    record.hasConfig = (header.flags & FlagHasConfig) != 0;
    EEPROM.get(RecordOffset + sizeof(RecordHeader), record.config);
    record.sensorCount = min((int)header.sensorCount, MaxRecordIds);
    record.actuatorCount = min((int)header.actuatorCount, MaxRecordIds - record.sensorCount);
    ReadIdList(RecordIdsOffset, record.sensorCount, record.sensors);
    ReadIdList(RecordIdsOffset + record.sensorCount * sizeof(StoredId), record.actuatorCount, record.actuators);
  }

  bool ReadConfig(BaseDevice &device)
  {
    EEPROM.begin(StorageSize);
    Record record;
    ReadRecord(record);
    EEPROM.end();
    if (record.hasConfig)
      ConfigToDevice(record.config, device);
    return record.hasConfig;
  }

  void WriteConfig(const BaseDevice &device)
  {
    EEPROM.begin(StorageSize);
    Record record;
    ReadRecord(record);
    DeviceToConfig(device, record.config);
    record.hasConfig = true;
    WriteRecord(record);
    EEPROM.end();
  }

  int ReadStoredIds(bool sensors, StoredId *&ids)
  {
    EEPROM.begin(StorageSize);
    Record record;
    ReadRecord(record);
    EEPROM.end();

    int count = sensors ? record.sensorCount : record.actuatorCount;
    StoredId *&source = sensors ? record.sensors : record.actuators;
    ids = source != nullptr ? source : new StoredId[1];
    source = nullptr; // ownership moves to the caller
    return count;
  }

  void WriteStoredIds(bool sensors, const StoredId *ids, int count)
  {
    EEPROM.begin(StorageSize);
    Record record;
    ReadRecord(record);

    StoredId *copy = new StoredId[count > 0 ? count : 1];
    memcpy(copy, ids, count * sizeof(StoredId));
    if (sensors)
    {
      delete[] record.sensors;
      record.sensors = copy;
      record.sensorCount = count;
    }
    else
    {
      delete[] record.actuators;
      record.actuators = copy;
      record.actuatorCount = count;
    }
    if (record.sensors == nullptr)
      record.sensors = new StoredId[1];
    if (record.actuators == nullptr)
      record.actuators = new StoredId[1];

    WriteRecord(record);
    EEPROM.end();
  }

  void ClearAll()
  {
    EEPROM.begin(StorageSize);
    for (int i = 0; i < StorageSize; i++) // the legacy area too, so the migration cannot bring old data back
      EEPROM.write(i, 0xFF);
    EEPROM.commit();
    EEPROM.end();
  }
}
#endif

// ---------- BaseDevice ----------
void SaveBaseDevice(const BaseDevice &baseDevice)
{
  WriteConfig(baseDevice);
}

void ReadBaseDevice(BaseDevice &device)
{
  bool found = ReadConfig(device);
  GetGlobalVariables()->initialized = found;
  if (!found)
  {
    DebugMessage("No configuration saved!");
    return;
  }
  DebugPrintConfig(device);
}

// ---------- Sensors and actuators ----------
template <typename T>
void LoadIds(T *items, byte count, bool sensors, const char *kind)
{
  StoredId *stored = nullptr;
  int storedCount = ReadStoredIds(sensors, stored);
  if (storedCount == 0)
  {
    DebugMessage("No " + String(kind) + " IDs are saved!");
    delete[] stored;
    return;
  }

  uint32_t *hashes = new uint32_t[count > 0 ? count : 1];
  int16_t *match = new int16_t[count > 0 ? count : 1];
  for (int i = 0; i < count; i++)
  {
    hashes[i] = DeclarationHash(items[i]);
  }
  MatchStoredIds(hashes, count, stored, storedCount, match);

  for (int i = 0; i < count; i++)
  {
    if (match[i] < 0)
    {
      DebugMessage(String(kind) + " [" + String(i) + "] has no saved ID");
      continue;
    }
    strlcpy(items[i].id, stored[match[i]].id, IdStringLength);
    items[i].isInitialized = true;
    DebugMessage(String(kind) + " [" + String(i) + "] ID: " + String(items[i].id) +
                 (match[i] != i ? " (saved at position " + String(match[i]) + ")" : ""));
  }

  delete[] hashes;
  delete[] match;
  delete[] stored;
}

template <typename T>
void SaveIds(T *items, byte count, bool sensors)
{
  StoredId *ids = new StoredId[count > 0 ? count : 1];
  for (int i = 0; i < count; i++)
  {
    if (items[i].isInitialized)
      strlcpy(ids[i].id, items[i].id, IdStringLength);
    else
      ids[i].id[0] = '\0';
    ids[i].hash = DeclarationHash(items[i]);
  }
  WriteStoredIds(sensors, ids, count);
  delete[] ids;
}

void SaveSensorIDs(Sensor *sensorArray, byte sensorArraySize)
{
  SaveIds(sensorArray, sensorArraySize, true);
}

void LoadSensors(Sensor *sensorArray, byte sensorArraySize)
{
  LoadIds(sensorArray, sensorArraySize, true, "Sensor");
}

void SaveActuatorIDs(Actuator *actuatorArray, byte actuatorArraySize)
{
  SaveIds(actuatorArray, actuatorArraySize, false);
}

void LoadActuators(Actuator *actuatorArray, byte actuatorArraySize)
{
  LoadIds(actuatorArray, actuatorArraySize, false, "Actuator");
}

// ---------- Clear all saved data ----------
void ClearStorage()
{
  ClearAll();
}
