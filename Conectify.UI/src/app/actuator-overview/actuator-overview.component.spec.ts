import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { ActuatorOverviewComponent } from './actuator-overview.component';

describe('ActuatorOverviewComponent', () => {
  let component: ActuatorOverviewComponent;
  let fixture: ComponentFixture<ActuatorOverviewComponent>;

  beforeEach(async () => {
    await configureAppTestBed();
  });

  beforeEach(() => {
    fixture = TestBed.createComponent(ActuatorOverviewComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
