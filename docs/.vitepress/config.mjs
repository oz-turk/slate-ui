import { defineConfig } from 'vitepress'

const repo = 'https://github.com/oz-turk/slate-ui'

export default defineConfig({
  lang: 'en-US',
  title: 'Slate',
  description: 'User guide for Slate, a control panel for Grasshopper.',

  // Served from https://oz-turk.github.io/slate-ui/
  base: '/slate-ui/',

  themeConfig: {
    nav: [
      { text: 'Guide', link: '/getting-started' },
      { text: 'Shortcuts', link: '/shortcuts' },
      { text: 'Changelog', link: `${repo}/blob/master/CHANGELOG.md` },
    ],

    sidebar: [
      {
        text: 'Guide',
        items: [
          { text: 'Getting started', link: '/getting-started' },
          { text: 'Controls', link: '/controls' },
          { text: 'Layout', link: '/layout' },
          { text: 'Scenes and viewport', link: '/scenes-and-viewport' },
        ],
      },
      {
        text: 'Reference',
        items: [
          { text: 'Shortcuts', link: '/shortcuts' },
          { text: 'Troubleshooting', link: '/troubleshooting' },
        ],
      },
    ],

    outline: { level: [2, 3] },
    search: { provider: 'local' },
    socialLinks: [{ icon: 'github', link: repo }],

    editLink: {
      pattern: `${repo}/edit/master/docs/:path`,
      text: 'Suggest a change to this page',
    },

    footer: {
      message: 'Released under the GPLv3 License.',
    },
  },
})
