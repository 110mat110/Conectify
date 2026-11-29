import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { DasboardAddDeviceDialogComponent } from './dasboard-add-device-dialog.component';

describe('DasboardAddDeviceDialogComponent', () => {
  let component: DasboardAddDeviceDialogComponent;
  let fixture: ComponentFixture<DasboardAddDeviceDialogComponent>;

  beforeEach(async () => {
    await configureAppTestBed({ dialogData: { dashboard: { id: 'test', name: 'Test', background: '', type: 0 }, params: {} } });

    fixture = TestBed.createComponent(DasboardAddDeviceDialogComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
