import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { of } from 'rxjs';
import { configureAppTestBed } from 'src/testing/app-testing';
import { environment } from 'src/environments/environment';
import { Metadata } from 'src/models/metadata';

import { DeviceComponent } from './device.component';

describe('DeviceComponent', () => {
  let component: DeviceComponent;
  let fixture: ComponentFixture<DeviceComponent>;

  beforeEach(async () => {
    await configureAppTestBed();
  });

  beforeEach(() => {
    fixture = TestBed.createComponent(DeviceComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});

describe('DeviceComponent metadata', () => {
  const api = environment.serverUrl + '/api/';
  let component: DeviceComponent;
  let http: HttpTestingController;

  const metadata = (id: string, name: string, extra: Partial<Metadata> = {}): Metadata =>
    ({ id, name, metadataId: 'type-' + name, numericValue: null as any, stringValue: '', unit: '', minVal: null as any, maxVal: null as any, ...extra });

  /** Opens thing "d1" with sensor "s1" and actuator "a1"; the sensor's list repeats the device metadata, as the server does. */
  function openThing(deviceMetadata: Metadata[]): void {
    component.ngOnInit();
    http.expectOne(api + 'device/all').flush([]);
    http.expectOne(api + 'metadata/all').flush([
      { id: 'type-Visible', name: 'Visible', exclusive: true },
      { id: 'type-Room', name: 'Room', exclusive: false },
    ]);
    http.expectOne(api + 'device/d1').flush({ id: 'd1', name: 'Thing', ipAdress: '10.0.0.5', macAdress: '', state: 2, metadata: [] });
    http.expectOne(api + 'sensors/by-device/d1').flush([{ id: 's1', name: 'Temperature', sourceDeviceId: 'd1', metadata: [] }]);
    http.expectOne(api + 'actuators/by-device/d1').flush([{ id: 'a1', name: 'Relay', sourceDeviceId: 'd1', metadata: [], sensorId: 's1' }]);

    http.expectOne(api + 'device/d1/metadata').flush(deviceMetadata);
    http.expectOne(api + 'sensors/s1/metadata').flush([metadata('m-s1', 'Visible', { numericValue: 1 }), ...deviceMetadata]);
    http.expectOne(api + 'actuators/a1/metadata').flush([]);
  }

  beforeEach(async () => {
    await configureAppTestBed({
      providers: [{ provide: ActivatedRoute, useValue: { paramMap: of(convertToParamMap({ id: 'd1' })) } }],
    });
    // Template not rendered: the cubes would load their own data.
    component = TestBed.createComponent(DeviceComponent).componentInstance;
    http = TestBed.inject(HttpTestingController);
  });

  it('lists device, sensors and actuators and keeps device metadata out of the sensor\'s own list', () => {
    openThing([metadata('m-d1', 'Room', { stringValue: 'Kitchen' })]);

    expect(component.targets.map(t => t.kind + ':' + t.id)).toEqual(['device:d1', 'sensor:s1', 'actuator:a1']);
    const sensor = component.targets[1];
    expect(sensor.metadata.map(m => m.id)).toEqual(['m-s1']);
    expect(sensor.inherited.map(m => m.id)).toEqual(['m-d1']);
    expect(component.targets[0].metadata.map(m => m.id)).toEqual(['m-d1']);
  });

  it('saves to every selected row on its own endpoint, sending empty numbers as null', () => {
    openThing([]);
    component.toggleAll(true);
    component.form.setValue({ metadataId: 'type-Visible', numericValue: 0, stringValue: '', unit: '', minVal: null, maxVal: null });

    component.saveToSelected();

    const device = http.expectOne(api + 'device/metadata');
    const sensor = http.expectOne(api + 'sensors/metadata');
    const actuator = http.expectOne(api + 'actuators/metadata');
    expect(device.request.body).toEqual(jasmine.objectContaining({ deviceId: 'd1', metadataId: 'type-Visible', numericValue: 0, minVal: null, maxVal: null }));
    expect(sensor.request.body.deviceId).toBe('s1');
    expect(actuator.request.body.deviceId).toBe('a1');

    device.flush(null);
    sensor.flush(null, { status: 400, statusText: 'Bad Request' });
    actuator.flush(null);

    expect(component.status?.error).toBeTrue();
    expect(component.status?.text).toContain('2 of 3');
    expect(component.status?.text).toContain('Temperature');
    expect(component.busy).toBeFalse();
    // reloads the metadata afterwards
    http.expectOne(api + 'device/d1/metadata');
  });

  it('removes the chosen type only from selected rows that have it', () => {
    openThing([]);
    spyOn(window, 'confirm').and.returnValue(true);
    component.selectOnly('sensor');
    component.form.controls.metadataId.setValue('type-Visible');

    component.removeFromSelected();

    http.expectOne({ method: 'DELETE', url: api + 'metadata/m-s1' }).flush(null);
    expect(component.status?.error).toBeFalse();
  });

  it('edits a metadata in place: its chip selects only its row and Save sends its id', () => {
    openThing([metadata('m-d1', 'Room', { stringValue: 'Kitchen' })]);
    component.toggleAll(true);
    const device = component.targets[0];

    component.edit(device, device.metadata[0]);
    expect(component.selectedTargets).toEqual([device]);
    expect(component.form.controls.stringValue.value).toBe('Kitchen');

    component.form.controls.stringValue.setValue('Living room');
    component.saveToSelected();

    const request = http.expectOne(api + 'device/metadata');
    expect(request.request.body).toEqual(jasmine.objectContaining({ id: 'm-d1', deviceId: 'd1', metadataId: 'type-Room', stringValue: 'Living room' }));
  });

  it('sends the edited id only to the row it belongs to', () => {
    openThing([metadata('m-d1', 'Room', { stringValue: 'Kitchen' })]);
    component.edit(component.targets[0], component.targets[0].metadata[0]);
    component.targets[1].selected = true;

    component.saveToSelected();

    expect(http.expectOne(api + 'device/metadata').request.body.id).toBe('m-d1');
    expect(http.expectOne(api + 'sensors/metadata').request.body.id).toBeUndefined();
  });

  it('adds a new metadata after Clear values', () => {
    openThing([metadata('m-d1', 'Room', { stringValue: 'Kitchen' })]);
    component.edit(component.targets[0], component.targets[0].metadata[0]);

    component.clearForm();
    component.saveToSelected();

    expect(http.expectOne(api + 'device/metadata').request.body.id).toBeUndefined();
  });

  it('shows the device IP in the panel without Source metadata', () => {
    openThing([]);

    expect(component.panelFromSource).toBeFalse();
    expect(component.panelLink).toBe('http://10.0.0.5/');
  });

  it('shows Source metadata in the panel with <server> replaced', () => {
    openThing([metadata('m-src', 'Source', { stringValue: '<server>:5010/api' })]);

    expect(component.panelFromSource).toBeTrue();
    expect(component.panelLink).toBe('http://' + new URL(environment.serverUrl).hostname + ':5010/api');
  });

  it('finds Source whose type name has other case or surrounding spaces', () => {
    openThing([metadata('m-src', ' source ', { stringValue: 'http://shelly.home:5015/' })]);

    expect(component.panelFromSource).toBeTrue();
    expect(component.panelLink).toBe('http://shelly.home:5015/');
  });

  it('skips an empty Source and uses the one with a link', () => {
    openThing([
      metadata('m-empty', 'Source', { stringValue: '  ' }),
      metadata('m-src', 'Source', { stringValue: 'http://shelly.home:5015/' }),
    ]);

    expect(component.panelFromSource).toBeTrue();
    expect(component.panelLink).toBe('http://shelly.home:5015/');
  });

  it('tells a failed device metadata load from no Source', () => {
    component.ngOnInit();
    http.expectOne(api + 'device/all').flush([]);
    http.expectOne(api + 'metadata/all').flush([]);
    http.expectOne(api + 'device/d1').flush({ id: 'd1', name: 'Thing', ipAdress: '10.0.0.5', macAdress: '', state: 2, metadata: [] });
    http.expectOne(api + 'sensors/by-device/d1').flush([]);
    http.expectOne(api + 'actuators/by-device/d1').flush([]);
    http.expectOne(api + 'device/d1/metadata').flush('boom', { status: 500, statusText: 'Server Error' });

    expect(component.deviceTarget?.loadFailed).toBeTrue();
    expect(component.sourceUnknown).toBeTrue();
    expect(component.panelFromSource).toBeFalse();
    expect(component.panelLink).toBe('http://10.0.0.5/');
  });

  it('ignores Source on a sensor or actuator - the panel belongs to the device', () => {
    component.ngOnInit();
    http.expectOne(api + 'device/all').flush([]);
    http.expectOne(api + 'metadata/all').flush([]);
    http.expectOne(api + 'device/d1').flush({ id: 'd1', name: 'Thing', ipAdress: '10.0.0.5', macAdress: '', state: 2, metadata: [] });
    http.expectOne(api + 'sensors/by-device/d1').flush([]);
    http.expectOne(api + 'actuators/by-device/d1').flush([{ id: 'a1', name: 'Relay', sourceDeviceId: 'd1', metadata: [], sensorId: 's1' }]);
    http.expectOne(api + 'device/d1/metadata').flush([]);
    http.expectOne(api + 'actuators/a1/metadata').flush([metadata('m-src', 'Source', { stringValue: 'http://shelly.home:5015/' })]);

    expect(component.panelFromSource).toBeFalse();
    expect(component.panelLink).toBe('http://10.0.0.5/');
  });
});
