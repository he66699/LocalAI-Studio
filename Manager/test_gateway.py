import unittest,json,shutil,uuid
from pathlib import Path
import gateway as g

class Test(unittest.TestCase):
    def setUp(self):
        root=Path(__file__).resolve().parent / ('.test-' + uuid.uuid4().hex)
        root.mkdir()
        self.addCleanup(shutil.rmtree, root)
        g.DATA=root/'data'
        g.DATA.mkdir()
        g.DB=g.DATA/'test.db'
        self.r=dict(name='code',key='a'*32,port=18089,prefix='/code',modules=['a@1'],policy='before')
        self.cfg=dict(routes=[self.r],prompts={'a@1':'{{#if api=code}}hello {{/if}}{{username}}'},libraries={'A':str(root/'notes')})
        self.r['username']='Bob'
        self.c=g.db()
        self.addCleanup(self.c.close)
    def test_access(self):
        route=lambda key,local:g.route_for(self.cfg,18089,'/code/v1/chat/completions',key,local)
        self.assertIsNone(route('bad',True))
        self.assertIsNone(route('a'*32,False))
        self.assertEqual(route('a'*32,True),self.r)
        self.cfg['routes'].append(self.r)
        self.assertIsNone(route('a'*32,True))
    def test_policy(self):
        for mode,expected in [('before',['hello Bob','client','question']),('after',['client','hello Bob','question']),('off',['client','question']),('replace',['hello Bob','question'])]:
            self.r['policy']=mode
            d={'messages':[dict(role='system',content='client'),dict(role='user',content='question')]}
            g.inject(d,self.r,self.cfg,self.c)
            self.assertEqual([m['content'] for m in d['messages']],expected)
    def test_knowledge(self):
        folder=Path(self.cfg['libraries']['A'])
        folder.mkdir()
        f=folder/'manual.md'
        f.write_text('STM32 编码器测试',encoding='utf8')
        (g.DATA/'gateway.json').write_text(json.dumps(self.cfg))
        g.index()
        g.index()
        self.assertIn('STM32',g.retrieve(self.c,'A','编码器',100))
        self.assertFalse(g.retrieve(self.c,'B','编码器',100))
        f.unlink()
        g.index()
        self.assertFalse(g.retrieve(self.c,'A','编码器',100))
if __name__=='__main__':unittest.main()
