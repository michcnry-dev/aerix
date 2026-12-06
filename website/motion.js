// AERIX website motion: sections glide and un-blur into view as you scroll, and the header firms up once you
// leave the top. Nothing runs when the visitor's system asks for reduced motion (see the <head> script).
(function () {
  window.aerixMotion = true;
  var root = document.documentElement;
  if (!root.classList.contains('motion')) return;

  var nav = document.querySelector('.nav');
  var onScroll = function () { nav && nav.classList.toggle('scrolled', window.scrollY > 8); };
  window.addEventListener('scroll', onScroll, { passive: true });
  onScroll();

  // [selector, blur?] Items in the same parent come in one after another.
  var groups = [
    ['.hero .wrap > *', true],
    ['.section-head', true],
    ['.showcase > *', true],
    ['.grid > .card', false],
    ['.card.download', false],
    ['.faq > details', false]
  ];
  var items = [];
  groups.forEach(function (g) {
    document.querySelectorAll(g[0]).forEach(function (el) {
      var siblings = Array.prototype.filter.call(el.parentElement.children, function (c) { return c.matches(g[0]); });
      el.style.setProperty('--delay', Math.min(siblings.indexOf(el), 6) * 0.08 + 's');
      el.classList.add('reveal');
      if (g[1]) el.classList.add('soft');
      items.push(el);
    });
  });

  // Once shown, drop the animation classes so hover effects work without delay.
  var settle = function (el) {
    var finished = false;
    var done = function (e) {
      if (finished || (e && (e.target !== el || e.propertyName !== 'opacity'))) return;
      finished = true;
      el.removeEventListener('transitionend', done);
      el.classList.remove('reveal', 'soft', 'in');
      el.style.removeProperty('--delay');
    };
    el.addEventListener('transitionend', done);
    setTimeout(done, 2000); // in case the browser skips the transition
  };

  var show = function (el) { settle(el); el.classList.add('in'); };

  if (!('IntersectionObserver' in window)) { items.forEach(show); return; }
  var observer = new IntersectionObserver(function (entries) {
    entries.forEach(function (entry) {
      if (!entry.isIntersecting) return;
      observer.unobserve(entry.target);
      show(entry.target);
    });
  }, { rootMargin: '0px 0px -8% 0px', threshold: 0.08 });

  // Make the browser apply the hidden state now, so the change to "in" is animated rather than instant.
  items.forEach(function (el) { void getComputedStyle(el).opacity; });
  requestAnimationFrame(function () {
    requestAnimationFrame(function () { items.forEach(function (el) { observer.observe(el); }); });
  });
})();
