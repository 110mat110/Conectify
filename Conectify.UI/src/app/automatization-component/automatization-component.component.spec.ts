import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';

import { AutomatizationComponentComponent } from './automatization-component.component';

describe('AutomatizationComponentComponent', () => {
  let component: AutomatizationComponentComponent;
  let fixture: ComponentFixture<AutomatizationComponentComponent>;

  beforeEach(async () => {
    await configureAppTestBed();
  });

  beforeEach(() => {
    fixture = TestBed.createComponent(AutomatizationComponentComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
