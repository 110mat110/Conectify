import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { ActuatorCubeComponent } from './actuator-cube.component';

describe('ActuatorCubeComponent', () => {
  let component: ActuatorCubeComponent;
  let fixture: ComponentFixture<ActuatorCubeComponent>;

  beforeEach(async () => {
    await configureAppTestBed();
  });

  beforeEach(() => {
    fixture = TestBed.createComponent(ActuatorCubeComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
