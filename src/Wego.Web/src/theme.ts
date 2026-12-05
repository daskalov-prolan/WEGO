import { createTheme, Drawer, Modal, type MantineColorsTuple } from '@mantine/core'

// The dark petrol of the WEGO vans (#0f6378 is shade 7, #08394a shade 9).
const wego: MantineColorsTuple = [
  '#e7f2f5',
  '#c8e1e8',
  '#a2cbd7',
  '#77b2c3',
  '#4f98ae',
  '#2f8199',
  '#1a7088',
  '#0f6378',
  '#0b4d5e',
  '#08394a',
]

// The signal red of the WEGO logo, the one red of the whole app: every shade from 3 on is the same, so that no other
// red appears (also where Mantine's own red is asked for). Shades 0 to 2 are light tints of it: Mantine takes them
// as the background of light buttons and notes (variant "light": shade 1, hovered 2) - in full red the red writing
// on them could not be read.
const WEGO_RED = '#d71f27'
const wegoRed: MantineColorsTuple = ['#fdf1f1', '#fbe9e9', '#f8dcdd', ...Array(7).fill(WEGO_RED)] as unknown as MantineColorsTuple

export const theme = createTheme({
  primaryColor: 'wego',
  primaryShade: 7,
  colors: { wego, wegoRed, red: wegoRed },
  fontFamily: "'europa', 'Segoe UI', system-ui, sans-serif",
  headings: { fontFamily: "'europa', 'Segoe UI', system-ui, sans-serif" },
  defaultRadius: 'md',
  cursorType: 'pointer',
  components: {
    // An open dialog locks the page from scrolling, but not from zooming with two fingers.
    Modal: Modal.extend({ defaultProps: { removeScrollProps: { allowPinchZoom: true } } }),
    Drawer: Drawer.extend({ defaultProps: { removeScrollProps: { allowPinchZoom: true } } }),
  },
})
