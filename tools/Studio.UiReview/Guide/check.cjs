// Optional manual-release check. The WPF application and guide generator do not need Node or Playwright.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { chromium } = require('playwright');

async function check() {
  const file = path.resolve(process.argv[2] || 'artifacts/ui-review/HUONG-DAN.html');
  if (!fs.statSync(file).isFile()) throw new Error('Provide a generated HUONG-DAN.html file.');
  const shots = process.argv[3] && path.resolve(process.argv[3]);
  if (shots) fs.mkdirSync(shots, { recursive: true });
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    const page = await browser.newPage({ offline: true, locale: 'vi-VN', reducedMotion: 'reduce' });
    const errors = [], requests = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('request', r => { if (/^https?:/.test(r.url())) requests.push(r.url()) });
    page.setDefaultTimeout(5000);
    await page.goto(pathToFileURL(file).href);
    const topics = await page.locator('#nav button').count();
    assert.equal(topics, 12);
    assert.equal(await page.locator('#select option').count(), topics);
    let views = 0, marks = 0;
    for (const [width, height] of [[1440, 900], [1024, 768], [390, 844], [320, 620]]) {
      await page.setViewportSize({ width, height });
      for (const language of ['vi', 'en']) {
        if (await page.locator('html').getAttribute('lang') !== language) await page.locator('#language').click();
        assert.equal(await page.locator('html').getAttribute('lang'), language);
        for (let i = 0; i < topics; i++) {
          if (width > 1130) await page.locator('#nav button').nth(i).click();
          else await page.locator('#select').selectOption(String(i));
          await page.locator('#screen').evaluate(img => img.decode());
          const place = language + '/' + width + '/' + (i + 1);
          const layout = await page.evaluate(() => {
            const img = document.getElementById('screen');
            const article = document.querySelector('article');
            return {
              overflow: document.documentElement.scrollWidth - innerWidth,
              articleWidth: article.clientWidth, imageWidth: img.clientWidth,
              valid: img.src.startsWith('data:image/png;base64,') && img.alt.length > 15 &&
                img.naturalWidth === Number(img.getAttribute('width')) && img.naturalHeight === Number(img.getAttribute('height')),
              selected: document.getElementById('select').selectedIndex,
              present: document.querySelectorAll('#nav [aria-current="page"]').length
            };
          });
          assert(layout.overflow <= 1 && layout.imageWidth > 205 && layout.imageWidth <= layout.articleWidth &&
            layout.valid && layout.selected === i && layout.present === 1, place + ' ' + JSON.stringify(layout));
          views++;
          for (const index of [0, 1, 2]) {
            const topic = page.locator('.topic').nth(index);
            if (await topic.getAttribute('aria-expanded') !== 'true') await topic.click();
            const box = await page.evaluate(() => {
              const element = id => document.getElementById(id);
              const mark = element('mark').getBoundingClientRect(), image = element('screen').getBoundingClientRect();
              return { matches: document.querySelectorAll('.topic[aria-expanded=true]').length,
                fits: mark.width > 3 && mark.height > 3 && mark.x >= image.x - 1 && mark.y >= image.y - 1 &&
                  mark.right <= image.right + 1 && mark.bottom <= image.bottom + 1,
                label: element('mark').dataset.n, overflow: document.documentElement.scrollWidth - innerWidth };
            });
            assert(box.fits && box.matches === 1 && Number(box.label) === index + 1 && box.overflow <= 1,
              place + ' ' + JSON.stringify(box));
            await page.locator('#zoom').click();
            await page.locator('#large').evaluate(img => img.decode());
            const centered = await page.evaluate(() => {
              const panel = document.getElementById('pan').getBoundingClientRect();
              const mark = document.getElementById('largeMark').getBoundingClientRect();
              const x = mark.left + mark.width / 2, y = mark.top + mark.height / 2;
              return x > panel.left && x < panel.right && y > panel.top && y < panel.bottom &&
                document.activeElement.id === 'close';
            });
            assert(centered, place + ' zoom marker ' + index + ' is outside the scroll viewport.');
            await page.keyboard.press('Escape');
            assert.equal(await page.locator('#dialog').isVisible(), false);
            assert.equal(await page.evaluate(() => document.activeElement.id), 'zoom');
            marks++;
          }
          await page.locator('#highlight').click();
          assert.equal(await page.locator('#mark').isVisible(), false);
          await page.locator('#highlight').click();
          if (shots && [1440, 390].includes(width) && [0, 2, 5, 7, 11].includes(i)) {
            await page.locator('.topic').first().click();
            await page.screenshot({ path: path.join(shots, language + '-' + width + '-' + i + '.png'), fullPage: true });
          }
        }
        await page.locator('#next').click();
        assert(await page.locator('#prev').isDisabled());
        await page.keyboard.press('ArrowRight');
        assert(!(await page.locator('#prev').isDisabled()));
        await page.keyboard.press('ArrowLeft');
        assert(await page.locator('#prev').isDisabled());
        console.log('GUIDE_VIEWPORT_OK', width, height, language);
      }
    }
    await page.goto(pathToFileURL(file).href + '#en/steam');
    await page.waitForFunction(() => document.getElementById('select').value === '2');
    await page.reload();
    assert.equal(await page.locator('#select').inputValue(), '2');
    await page.locator('.topic').nth(1).click();
    await page.locator('#language').click();
    assert.equal(await page.locator('#select').inputValue(), '2');
    assert.equal(await page.locator('.topic').nth(1).getAttribute('aria-expanded'), 'true');
    assert.equal(await page.locator('html').getAttribute('lang'), 'vi');
    assert.deepEqual(errors, []);
    assert.deepEqual(requests, []);
    console.log('GUIDE_OFFLINE_OK views=' + views + ' marks=' + marks + ' scriptErrors=0 http=0');
  } finally {
    await browser.close();
  }
}

check().catch(error => { console.error(error); process.exitCode = 1; });
