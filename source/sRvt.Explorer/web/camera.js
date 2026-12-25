// Where the 3D view is seen from. It turns about a point and never rolls: Z stays up, as in Revit's own 3D views.
// Only numbers here, no page and no graphics. Lengths are in feet.

const FIELD = 35 * Math.PI / 180; // from the bottom of the view to its top
const STEEPEST = Math.PI / 2 - 0.001; // straight down has no up

const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

export class Camera {
  constructor() { this.fit([1, 1, 1]); }

  /** See all of a box around the origin, from the south-east and above, as Revit's {3D} view does at first. */
  fit(size, aspect = 1) {
    this.radius = Math.max(Math.hypot(...size) / 2, 1e-3);
    this.target = [0, 0, 0];
    this.turn = -Math.PI / 4; // of the eye about Z, from the X axis
    this.tilt = Math.PI / 6; // of the eye above the ground
    const narrow = Math.min(1, aspect);
    this.distance = this.radius / Math.sin(Math.atan(Math.tan(FIELD / 2) * narrow)) * 1.05;
  }

  /** See all of a part of the scene, from where it is seen now. */
  look(low, high, aspect = 1) {
    this.target = low.map((l, i) => (l + high[i]) / 2);
    const size = Math.max(Math.hypot(...high.map((h, i) => h - low[i])) / 2, this.radius * 0.02);
    this.distance = size / Math.sin(Math.atan(Math.tan(FIELD / 2) * Math.min(1, aspect))) * 1.4;
  }

  /** The line of sight through a place of the view, from the middle and up, in parts of its height. way goes 1 foot into depth. */
  ray(x, y) {
    const { right, up, back } = this.axes;
    const height = 2 * Math.tan(FIELD / 2);
    return { from: this.target.map((t, i) => t + back[i] * this.distance), way: back.map((b, i) => (right[i] * x + up[i] * y) * height - b) };
  }

  /** Where a point is in the view, in the same parts, with its depth in feet. */
  place(point) {
    const { right, up, back } = this.axes;
    const from = point.map((p, i) => p - this.target[i]);
    const depth = this.distance - dot(from, back);
    const height = 2 * depth * Math.tan(FIELD / 2);
    return [dot(from, right) / height, dot(from, up) / height, depth];
  }

  /** Turn the scene as if it were dragged: x to the right and y down, in parts of the height of the view. */
  orbit(x, y) {
    this.turn = (this.turn - x * Math.PI) % (2 * Math.PI);
    this.tilt = Math.max(-STEEPEST, Math.min(STEEPEST, this.tilt + y * Math.PI));
  }

  /** Move the scene with the pointer, in the same parts. What is at the target stays under it. */
  pan(x, y) {
    const { right, up } = this.axes;
    const height = 2 * this.distance * Math.tan(FIELD / 2);
    this.target = this.target.map((t, i) => t - right[i] * x * height + up[i] * y * height);
  }

  /** Go nearer for a factor below 1. x and y: the place that stays where it is, from the middle and up, in parts of the height. */
  zoom(factor, x = 0, y = 0) {
    const before = this.distance;
    this.distance = Math.max(this.radius * 0.02, Math.min(this.radius * 50, this.distance * factor));
    const left = 1 - this.distance / before;
    const { right, up } = this.axes;
    const height = 2 * before * Math.tan(FIELD / 2);
    this.target = this.target.map((t, i) => t + (right[i] * x + up[i] * y) * height * left);
  }

  /** back is from the target to the eye. right is always level. */
  get axes() {
    const [st, ct, sp, cp] = [Math.sin(this.turn), Math.cos(this.turn), Math.sin(this.tilt), Math.cos(this.tilt)];
    return { right: [-st, ct, 0], up: [-ct * sp, -st * sp, cp], back: [ct * cp, st * cp, sp] };
  }

  /** From the scene to the screen, for a graphics card: 16 numbers, column by column. */
  matrix(aspect) {
    const { right, up, back } = this.axes;
    const eye = this.target.map((t, i) => t + back[i] * this.distance);
    // As tight around the scene as can be, since depth has few steps.
    const middle = dot(eye, back);
    const near = Math.max(middle - this.radius * 1.1, this.distance * 0.01);
    const far = Math.max(middle + this.radius * 1.1, near * 2);
    const scale = 1 / Math.tan(FIELD / 2);
    const [sx, sy, sz, tz] = [scale / aspect, scale, (far + near) / (near - far), 2 * far * near / (near - far)];
    const [x, y, z] = [-dot(right, eye), -dot(up, eye), -dot(back, eye)];
    return [0, 1, 2].flatMap(i => [right[i] * sx, up[i] * sy, back[i] * sz, -back[i]]).concat([x * sx, y * sy, z * sz + tz, -z]);
  }
}
