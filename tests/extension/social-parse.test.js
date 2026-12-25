// Tests for src/browser-extension/social-parse.js with made-up data in the shapes Facebook's and
// Instagram's web pages receive (no real account data). Run:  node --test tests/extension
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const social = { ...require('../../src/browser-extension/social-parse.js'), ...require('../../src/browser-extension/social-library.js') };
const instagram = require('../../src/browser-extension/instagram-parse.js');

const fb = (name) => `https://scontent-arn2-1.xx.fbcdn.net/v/t39.30808-6/${name}?_nc_cat=1&oh=x`;
const vid = (name) => `https://video-arn2-1.xx.fbcdn.net/o1/v/t2/${name}?tag=x`;
const photo = (id, name) => ({ __typename: 'Photo', id, image: { uri: fb(`${name}_n.jpg`), width: 590, height: 590 }, viewer_image: { uri: fb(`${name}_n.jpg`), width: 2048, height: 2048 } });

const videoItem = (json) => social.extractText(JSON.stringify(json)).find((i) => i.files[0].type === 'video');

test('facebook: old and new video fields, best quality first', () => {
  const shapes = [
    { __typename: 'Video', id: '1234567890', playable_url: vid('sd-video.mp4'), playable_url_quality_hd: vid('hd-video.mp4') },
    { __typename: 'Video', id: '1234567890', videoDeliveryLegacyFields: { browser_native_sd_url: vid('sd-video.mp4'), browser_native_hd_url: vid('hd-video.mp4') } },
    { __typename: 'Video', id: '1234567890', videoDeliveryResponseFragment: { videoDeliveryResponseResult: { progressive_urls: [
      { progressive_url: vid('sd-video.mp4'), metadata: { quality: 'SD' } }, { progressive_url: vid('hd-video.mp4'), metadata: { quality: 'HD' } }, { progressive_url: null }] } } }
  ];
  for (const media of shapes) {
    const item = videoItem({ data: { node: { post_id: '55555', actors: [{ name: 'Sample Page' }], attachments: [{ media }] } } });
    assert.equal(item.id, '1234567890');
    assert.deepEqual(item.files[0].versions.map((v) => v.quality), ['HD', 'SD']);
    assert.equal(item.files[0].url, vid('hd-video.mp4'));
    assert.equal(social.fileName(item, item.files[0], 0), 'Sample_Page_1234567890.mp4');
  }
});

test('facebook: photos keep the largest size, one post is a group, foreign hosts are dropped', () => {
  const json = { node: { post_id: '777777', actors: [{ name: 'A' }], attachments: [{ all_subattachments: { nodes: [
    { media: photo('100001', '11_22_33') }, { media: photo('100002', '44_55_66') },
    { media: { __typename: 'Photo', id: '100003', image: { uri: 'https://evil.example/x_n.jpg' } } },
    { media: { __typename: 'Video', id: '100004', playable_url: 'http://video.xx.fbcdn.net/insecure.mp4' } }] } }] } };
  const items = social.extractText(`${JSON.stringify(json)}\n{"label":"x"}`);
  assert.deepEqual(items.map((i) => [i.id, i.group, i.files[0].width]), [['100001', '777777', 2048], ['100002', '777777', 2048]]);
  const lib = new social.Library();
  items.forEach((i) => lib.add(i));
  assert.equal(lib.byFile('https://scontent-x.xx.fbcdn.net/v/other/size/11_22_33_n.jpg?stp=small').id, '100001');
  assert.equal(lib.inGroup('777777').length, 2);
  assert.equal(lib.inGroup('').length, 0);
});

test('instagram: carousel, story group and lookup by code or any picture size', () => {
  const cdn = (n) => `https://scontent.cdninstagram.com/v/t51/${n}`;
  const image = (n) => ({ image_versions2: { candidates: [{ url: cdn(`${n}_n.jpg`), width: 1080, height: 1350 }, { url: cdn(`s320/${n}_n.jpg`), width: 320, height: 400 }] } });
  const items = social.extractText(JSON.stringify({ data: { edges: [
    { node: { code: 'Carousel_1', pk: '9001', user: { username: 'some.one' }, carousel_media: [{ pk: '1', ...image('slide_one') }, { pk: '2', ...image('slide_two'), video_versions: [{ url: cdn('slide_two.mp4'), width: 720, height: 1280 }] }] } },
    { id: '42', reel_type: 'user_reel', user: { username: 'some.one' }, items: [{ pk: '8001', ...image('story_one') }, { pk: '8002', ...image('story_two') }] }
  ] } }), instagram);
  const lib = new social.Library();
  items.forEach((i) => lib.add(i));
  const post = lib.byCode('Carousel_1');
  assert.deepEqual(post.files.map((f) => f.type), ['image', 'video']);
  assert.equal(social.fileName(post, post.files[1], 1), 'some.one_Carousel_1_2.mp4');
  assert.equal(lib.byFile(cdn('e35/s640/slide_one_n.jpg?x=1')), post);
  assert.equal(lib.inGroup('stories:some.one').length, 2);
  assert.equal(lib.byId('8002').files[0].url, cdn('story_two_n.jpg'));
});

test('library keeps the fullest version of a post and stays within its limit', () => {
  const make = (id, files, code = '') => ({ site: 'instagram', id, code, group: '', username: '', keys: [`${id}-picture.jpg`], files });
  const f = (n, width = 100) => ({ type: 'image', url: `https://a.fbcdn.net/${n}-picture.jpg`, width, height: 100 });
  const lib = new social.Library(3);
  lib.add(make('1', [f('a'), f('b')], 'AAAAA'));
  lib.add(make('1', [f('a')]));
  assert.equal(lib.byId('1').files.length, 2);
  assert.equal(lib.byId('1').code, 'AAAAA');
  for (const id of ['2', '3', '4']) lib.add(make(id, [f(id)]));
  assert.equal(lib.items.size, 3);
  assert.equal(lib.byId('1'), null);
  assert.equal(lib.byKey.size, 3);
});

test('addresses', () => {
  const cases = {
    'https://www.instagram.com/p/Abc-12_x/?img_index=2': { code: 'Abc-12_x' },
    'https://www.instagram.com/some.one/reel/Abc12345/': { code: 'Abc12345' },
    '/reels/Abc12345/': { code: 'Abc12345' },
    'https://www.instagram.com/reels/audio/123456/': {},
    'https://www.instagram.com/stories/some.one/8001/': { story: 'stories', user: 'some.one', id: '8001' },
    'https://www.instagram.com/stories/highlights/555/': { story: 'highlight:555' },
    'https://www.facebook.com/watch/?v=1234567': { id: '1234567' },
    'https://www.facebook.com/reel/1234567/?s=x': { id: '1234567' },
    'https://www.facebook.com/page/videos/some-title/1234567/': { id: '1234567' },
    'https://www.facebook.com/photo/?fbid=1234567&set=a.1': { id: '1234567' },
    'https://www.facebook.com/page': {}
  };
  for (const [url, expected] of Object.entries(cases)) assert.deepEqual(social.idsInUrl(url), expected, url);
  assert.equal(social.isMediaUrl('https://fbcdn.net.evil.example/x.mp4'), false);
  assert.equal(social.isMediaUrl('https://x.fbcdn.net:8443/x.mp4'), false);
});

test('junk never throws', () => {
  for (const text of ['', 'playable_url', '{"playable_url":', '{"playable_url":null}', 'for (;;);{"playable_url":5}', null]) assert.deepEqual(social.extractText(text), []);
});

test('no script file is used in both worlds at the same moment (Chrome would load it only once)', () => {
  const { content_scripts: scripts } = require('../../src/browser-extension/manifest.json');
  const worlds = new Map();
  for (const s of scripts) for (const file of s.js) {
    const key = `${file} ${s.run_at}`;
    worlds.set(key, new Set([...(worlds.get(key) || []), s.world || 'ISOLATED']));
  }
  for (const [key, set] of worlds) assert.equal(set.size, 1, key);
});
