using System; using CityMcp;
// Roads that undo built again: an older undo step still finds them, and nothing else.
static class H { static int bad; static void Ok(string n, bool c) { Console.WriteLine((c?"ok   ":"FAIL ")+n); if(!c) bad++; }
 static Heirs.Id I(long id,uint a=1,uint b=0) => new Heirs.Id{id=id,first=a,last=b};
 static int Main() {
  var made=I(1,100,120); var player=I(9,500,510);
  Ok("nothing known",!Heirs.Of(made,I(2,200,220)));
  Heirs.Add(I(1,100,120),I(2,200,220));
  Ok("built again",Heirs.Of(made,I(2,200,220))); Ok("a piece of it after a split",Heirs.Of(made,I(3,205,210)));
  Ok("not a road of the player",!Heirs.Of(made,player)); Ok("not for another old road",!Heirs.Of(I(5,130,140),I(2,200,220)));
  // The old one had been split before it was replaced: the pieces have a part of its numbers and other ids.
  Heirs.Add(I(11,300,310),I(12,400,410)); Ok("a piece of the old one was replaced",Heirs.Of(I(10,300,330),I(12,400,410)));
  Heirs.Add(I(2,200,220),I(4,600,620)); Ok("built again twice",Heirs.Of(made,I(4,600,620))); Ok("and for the one between",Heirs.Of(I(2,200,220),I(4,600,620)));
  Heirs.Add(I(20),I(21)); Ok("without numbers the id counts",Heirs.Of(I(20),I(21))); Ok("roads without numbers are not all the same",!Heirs.Of(I(22),I(21))&&!Heirs.Of(I(20),I(23)));
  Heirs.Clear(); Ok("another city",!Heirs.Of(made,I(2,200,220)));
  Console.WriteLine(bad==0?"all ok":bad+" bad"); return bad==0?0:1; } }
