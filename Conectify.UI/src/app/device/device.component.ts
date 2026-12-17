import { Component, DestroyRef, OnInit, ChangeDetectionStrategy } from '@angular/core';
import { BreakpointObserver } from '@angular/cdk/layout';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, Validators } from '@angular/forms';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { ActivatedRoute, Router } from '@angular/router';
import { EMPTY, Observable, catchError, forkJoin, map, of, switchMap, tap } from 'rxjs';
import { BEFetcherService } from '../befetcher.service';
import { AdressesService } from '../adresses.service';
import { Device } from 'src/models/thing';
import { Actuator } from 'src/models/actuator';
import { Sensor } from 'src/models/sensor';
import { ApiMetadata, Metadata, MetadataTargetKind, SOURCE_METADATA } from 'src/models/metadata';

/** A row of the Metadata tab: the device itself or one of its sensors / actuators. */
export interface MetadataTarget {
  kind: MetadataTargetKind;
  id: string;
  name: string;
  /** Metadata stored on this item; they can be removed here. */
  metadata: Metadata[];
  /** Device metadata the server adds to a sensor's or actuator's list; shown read-only, they belong to the device row. */
  inherited: Metadata[];
  /** The server did not answer for this row: its lists are empty because they are unknown, not because it has none. */
  loadFailed: boolean;
  selected: boolean;
}

interface Thing {
  device: Device;
  sensors: Sensor[];
  actuators: Actuator[];
}

@Component({
    selector: 'app-device',
    templateUrl: './device.component.html',
    styleUrls: ['./device.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class DeviceComponent implements OnInit {

  devices: Device[] = [];
  deviceFilter = '';

  /** Id from the route; null for /device/-1, which opens the first device. */
  id: string | null = null;
  device?: Device;
  loading = false;
  loadError?: string;
  sensorCubes: { id: string[], visible: boolean }[] = [];
  actuatorCubes: { id: string, visible: boolean }[] = [];

  targets: MetadataTarget[] = [];
  availableMetadata: ApiMetadata[] = [];
  form = new FormGroup({
    metadataId: new FormControl<string | null>(null, Validators.required),
    numericValue: new FormControl<number | null>(null),
    stringValue: new FormControl('', { nonNullable: true }),
    unit: new FormControl('', { nonNullable: true }),
    minVal: new FormControl<number | null>(null),
    maxVal: new FormControl<number | null>(null),
  });
  /** Metadata copied into the form by clicking its chip - saving to its own row then changes it instead of adding another. */
  editingId?: string;
  busy = false;
  status?: { text: string, error: boolean };

  /** On a phone the list goes over the page instead of taking 240px of it for good. */
  narrow = false;

  panelLink?: string;
  panelUrl?: SafeResourceUrl;
  panelFromSource = false;
  /** The device's metadata could not be loaded, so whether it has a Source is not known. */
  sourceUnknown = false;

  readonly sourceName = SOURCE_METADATA;
  readonly serverHost = AdressesService.serverHost();
  readonly kindIcon: Record<MetadataTargetKind, string> = { device: 'developer_board', sensor: 'sensors', actuator: 'toggle_on' };
  readonly kindLabel: Record<MetadataTargetKind, string> = { device: 'Device', sensor: 'Sensor', actuator: 'Actuator' };

  constructor(private route: ActivatedRoute, private be: BEFetcherService, private router: Router,
    private sanitizer: DomSanitizer, private destroyRef: DestroyRef, private breakpoints: BreakpointObserver) { }

  ngOnInit(): void {
    this.breakpoints.observe('(max-width: 599.98px)')
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(state => this.narrow = state.matches);

    this.route.paramMap.pipe(
      map(params => params.get('id')),
      map(id => id && id !== '-1' ? id : null),
      tap(id => {
        this.reset(id);
        if (!id) {
          this.openFirstDevice();
        }
      }),
      switchMap(id => id ? this.loadThing(id) : EMPTY),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(thing => this.show(thing));

    this.be.getAllDevices().subscribe(devices => {
      this.devices = DeviceComponent.sortDevices(devices);
      if (!this.id) {
        this.openFirstDevice();
      }
    });

    this.be.getAllMetadata().subscribe(types => {
      this.availableMetadata = [...types].sort((a, b) => a.name.localeCompare(b.name));
    });
  }

  private openFirstDevice(): void {
    if (this.devices.length > 0) {
      this.router.navigate(['/device', this.devices[0].id], { replaceUrl: true });
    }
  }

  /** Online first, then not answering, then offline; by name within a state. */
  static sortDevices(devices: Device[]): Device[] {
    return [...devices].sort((a, b) => b.state - a.state || (a.name ?? '').localeCompare(b.name ?? ''));
  }

  get filteredDevices(): Device[] {
    const filter = this.deviceFilter.trim().toLowerCase();
    return filter
      ? this.devices.filter(d => d.name?.toLowerCase().includes(filter) || d.ipAdress?.toLowerCase().includes(filter))
      : this.devices;
  }

  stateLabel(state: number): string {
    switch (state) {
      case 2: return 'Online';
      case 1: return 'Not answering';
      default: return 'Offline';
    }
  }

  private reset(id: string | null): void {
    this.id = id;
    this.device = undefined;
    this.loading = !!id;
    this.loadError = undefined;
    this.sensorCubes = [];
    this.actuatorCubes = [];
    this.targets = [];
    this.editingId = undefined;
    this.status = undefined;
    this.panelLink = undefined;
    this.panelUrl = undefined;
    this.panelFromSource = false;
    this.sourceUnknown = false;
  }

  private loadThing(id: string): Observable<Thing> {
    return forkJoin({
      device: this.be.getDevice(id),
      sensors: this.be.getAllSensorsForDevice(id).pipe(catchError(() => of([] as Sensor[]))),
      actuators: this.be.getAllActuatorsForDevice(id).pipe(catchError(() => of([] as Actuator[]))),
    }).pipe(catchError(() => {
      this.loading = false;
      this.loadError = 'Cannot load this thing.';
      return EMPTY;
    }));
  }

  private show(thing: Thing): void {
    const byName = (a: { name: string }, b: { name: string }) => (a.name ?? '').localeCompare(b.name ?? '');
    const sensors = [...thing.sensors].sort(byName);
    const actuators = [...thing.actuators].sort(byName);

    this.device = thing.device;
    this.sensorCubes = sensors.map(s => ({ id: [s.id], visible: true }));
    this.actuatorCubes = actuators.map(a => ({ id: a.id, visible: true }));
    this.targets = [
      DeviceComponent.target('device', thing.device.id, thing.device.name),
      ...sensors.map(s => DeviceComponent.target('sensor', s.id, s.name)),
      ...actuators.map(a => DeviceComponent.target('actuator', a.id, a.name)),
    ];
    this.reloadMetadata();
  }

  private static target(kind: MetadataTargetKind, id: string, name: string): MetadataTarget {
    return { kind, id, name, metadata: [], inherited: [], loadFailed: false, selected: false };
  }

  /** Reloads metadata of every row; selection stays. */
  reloadMetadata(): void {
    const targets = this.targets;
    if (targets.length === 0) {
      return;
    }

    // A failed request is null, not an empty list - so the row (and the panel) can tell "none" from "unknown".
    forkJoin(targets.map(t => this.be.getMetadataOf(t.kind, t.id).pipe(catchError(() => of(null)))))
      .subscribe(lists => {
        if (targets !== this.targets) {
          return; // another thing was opened meanwhile
        }

        const deviceIndex = targets.findIndex(t => t.kind === 'device');
        const deviceMetadataIds = new Set((lists[deviceIndex] ?? []).map(m => m.id));
        targets.forEach((target, i) => {
          target.loadFailed = !lists[i];
          const list = [...(lists[i] ?? [])].sort((a, b) => (a.name ?? '').localeCompare(b.name ?? ''));
          const isInherited = (m: Metadata) => target.kind !== 'device' && deviceMetadataIds.has(m.id);
          target.metadata = list.filter(m => !isInherited(m));
          target.inherited = list.filter(isInherited);
        });

        this.loading = false;
        this.updatePanel();
      });
  }

  /** Name of the Source metadata type, compared without case and surrounding spaces ("Source " typed on the Metadata page counts too). */
  static isSourceName(name: string | undefined | null): boolean {
    return name?.trim().toLowerCase() === SOURCE_METADATA.toLowerCase();
  }

  /** Link of the first Source metadata that has a value: an empty Source does not hide one filled in next to it. */
  static sourceLink(metadata: Metadata[]): string | undefined {
    return metadata
      .filter(m => DeviceComponent.isSourceName(m.name))
      .map(m => m.stringValue?.trim())
      .find(link => !!link);
  }

  private updatePanel(): void {
    const source = DeviceComponent.sourceLink(this.deviceTarget?.metadata ?? []);
    this.panelFromSource = !!source;
    this.sourceUnknown = !!this.deviceTarget?.loadFailed;

    const link = source ? AdressesService.resolveServerLink(source)
      : this.device?.ipAdress ? "http://" + this.device.ipAdress + "/"
      : undefined;

    // A new SafeResourceUrl reloads the iframe, so only replace it when the link changes.
    if (link !== this.panelLink) {
      this.panelLink = link;
      this.panelUrl = link ? this.sanitizer.bypassSecurityTrustResourceUrl(link) : undefined;
    }
  }

  get deviceTarget(): MetadataTarget | undefined {
    return this.targets.find(t => t.kind === 'device');
  }

  get sourceTypeExists(): boolean {
    return this.availableMetadata.some(m => DeviceComponent.isSourceName(m.name));
  }

  // ---- selection ----

  get selectedTargets(): MetadataTarget[] {
    return this.targets.filter(t => t.selected);
  }

  get allSelected(): boolean {
    return this.targets.length > 0 && this.targets.every(t => t.selected);
  }

  get someSelected(): boolean {
    return this.targets.some(t => t.selected) && !this.allSelected;
  }

  toggleAll(selected: boolean): void {
    this.targets.forEach(t => t.selected = selected);
  }

  selectOnly(kind: MetadataTargetKind): void {
    this.targets.forEach(t => t.selected = t.kind === kind);
  }

  countOf(kind: MetadataTargetKind): number {
    return this.targets.filter(t => t.kind === kind).length;
  }

  // ---- form ----

  get selectedType(): ApiMetadata | undefined {
    return this.availableMetadata.find(m => m.id === this.form.controls.metadataId.value);
  }

  get isSourceSelected(): boolean {
    return DeviceComponent.isSourceName(this.selectedType?.name);
  }

  get sourcePreview(): string {
    const value = this.form.controls.stringValue.value.trim();
    return AdressesService.resolveServerLink(value || '<server>:5010/');
  }

  /**
   * Copies an existing metadata into the form and selects only its row, so that Save changes it.
   * More rows can be selected afterwards to give them the same metadata.
   */
  edit(target: MetadataTarget, metadata: Metadata): void {
    this.targets.forEach(t => t.selected = t === target);
    this.editingId = metadata.id;
    this.status = undefined;
    this.form.setValue({
      metadataId: metadata.metadataId,
      numericValue: metadata.numericValue ?? null,
      stringValue: metadata.stringValue ?? '',
      unit: metadata.unit ?? '',
      minVal: metadata.minVal ?? null,
      maxVal: metadata.maxVal ?? null,
    });
  }

  clearForm(): void {
    this.editingId = undefined;
    this.form.reset({ metadataId: this.form.controls.metadataId.value });
  }

  /** The id to send for a row: the edited metadata's, if it is this row's and of the chosen type. */
  private editedIdOn(target: MetadataTarget, typeId: string): string | undefined {
    const edited = this.editingId;
    return edited && target.metadata.some(m => m.id === edited && m.metadataId === typeId) ? edited : undefined;
  }

  static describe(metadata: Metadata): string {
    const value = [metadata.numericValue, metadata.stringValue, metadata.unit]
      .filter(v => v !== null && v !== undefined && v !== '')
      .join(' ');
    const range = metadata.minVal != null || metadata.maxVal != null
      ? `[${metadata.minVal ?? '…'} – ${metadata.maxVal ?? '…'}]`
      : '';
    return [value, range].filter(x => x).join(' ');
  }

  describe(metadata: Metadata): string {
    return DeviceComponent.describe(metadata);
  }

  // ---- actions ----

  /**
   * Adds the form's metadata to every selected row. Updates it instead where the type is exclusive,
   * and on the row of the metadata that was copied into the form.
   */
  saveToSelected(): void {
    const type = this.selectedType;
    const targets = this.selectedTargets;
    if (!type || targets.length === 0 || this.busy) {
      return;
    }

    const value = this.form.getRawValue();
    this.runAll(
      targets,
      t => this.be.sendMetadata(t.kind, {
        id: this.editedIdOn(t, type.id),
        name: type.name,
        metadataId: type.id,
        deviceId: t.id,
        numericValue: value.numericValue,
        stringValue: value.stringValue,
        unit: value.unit,
        minVal: value.minVal,
        maxVal: value.maxVal,
        typeValue: 0,
      }),
      t => t.name,
      `"${type.name}" saved`,
      type.exclusive ? '' : ` "${type.name}" is not exclusive: an item cannot get it twice with overlapping min–max.`);
  }

  /** Removes every metadata of the form's type from the selected rows. */
  removeFromSelected(): void {
    const type = this.selectedType;
    if (!type || this.busy) {
      return;
    }

    const found = this.selectedTargets.flatMap(target =>
      target.metadata.filter(m => m.metadataId === type.id).map(metadata => ({ target, metadata })));
    if (found.length === 0) {
      this.status = { text: `None of the selected items has "${type.name}".`, error: false };
      return;
    }
    if (!confirm(`Remove "${type.name}" from ${found.length} item(s)?`)) {
      return;
    }

    this.runAll(found, f => this.be.removeMetadata(f.metadata.id), f => f.target.name, `"${type.name}" removed`);
  }

  removeOne(target: MetadataTarget, metadata: Metadata): void {
    if (this.busy || !confirm(`Remove "${metadata.name}" from ${target.name}?`)) {
      return;
    }

    this.runAll([metadata], m => this.be.removeMetadata(m.id), () => target.name, `"${metadata.name}" removed`);
  }

  /** Runs one request per item, reports which items failed and reloads the metadata. */
  private runAll<T>(items: T[], call: (item: T) => Observable<unknown>, label: (item: T) => string, done: string, failHint = ''): void {
    this.busy = true;
    this.status = undefined;

    forkJoin(items.map(item => call(item).pipe(map(() => true), catchError(() => of(false)))))
      .subscribe(results => {
        const failed = items.filter((_, i) => !results[i]).map(label);
        this.status = failed.length === 0
          ? { text: `${done} (${items.length}).`, error: false }
          : { text: `${done} for ${items.length - failed.length} of ${items.length}. Failed: ${failed.join(', ')}.${failHint}`, error: true };
        this.busy = false;
        this.reloadMetadata();
      });
  }
}
