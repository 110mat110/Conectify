import { UiIcon, UiValue } from './UiCube';

export interface UiActuator {
  id: string;
  deviceId: string;
  sensorId: string;
  name: string;
  deviceName: string;
  showName: string | null;
  visible: boolean;
  latest: UiValue | null;
  ioType: number;
  minValue: number;
  maxValue: number;
  metadataValue: number;
  // Cover only: this actuator drives "up", the CoverDown one drives "down".
  coverDownActuatorId?: string | null;
  coverDownSensorId?: string | null;
  coverDownLatest?: UiValue | null;
  // Cover only: the actuator turning the slats, 0-100 % (CoverTilt metadata).
  coverTiltActuatorId?: string | null;
  coverTiltSensorId?: string | null;
  coverTiltLatest?: UiValue | null;
  // Cover only: the sensor with its position, 0 % closed - 100 % open (CoverPosition metadata).
  coverPositionSensorId?: string | null;
  coverPositionLatest?: UiValue | null;
  icons: UiIcon[];
}
